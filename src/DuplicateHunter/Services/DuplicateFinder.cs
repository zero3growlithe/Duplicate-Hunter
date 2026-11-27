using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DuplicateHunter.Models;

namespace DuplicateHunter.Services
{
    /// <summary>
    /// The scan itself. Two passes over the same file list:
    /// <list type="number">
    /// <item>files of equal size are hashed (a quick head hash first, the full SHA-256 only when that head
    /// agrees), which finds copies that were renamed;</item>
    /// <item>what is left is compared by name - and for music the length has to agree as well, so a live
    /// take is never thrown away because it shares a title with the studio version.</item>
    /// </list>
    /// The kept copy is decided afterwards by <see cref="GroupRanker"/>, so the priorities stay adjustable
    /// without rescanning anything.
    /// </summary>
    public sealed class DuplicateFinder
    {
        /// <summary>Enough bytes to tell two different videos of the same size apart, cheap enough to always read.</summary>
        private const int PartialHashBytes = 32 * 1024;

        private const int HashBufferBytes = 1024 * 1024;

        /// <summary>A name this close still counts as the same track when the lengths agree as well.</summary>
        private const double ConfirmedNameFloor = 0.60;

        private const int TokenPostingLimit = 3000;

        private const int MaxCandidatesPerFile = 300;

        private const int ProgressEveryFiles = 100;

        public Task<ScanResult> FindAsync(
            MatchOptions options,
            RankingPreferences ranking,
            IProgress<ScanProgress>? progress,
            CancellationToken cancellationToken)
        {
            return Task.Run(() => Find(options, ranking, progress, cancellationToken), cancellationToken);
        }

        private ScanResult Find(
            MatchOptions options,
            RankingPreferences ranking,
            IProgress<ScanProgress>? progress,
            CancellationToken cancellationToken)
        {
            Stopwatch watch = Stopwatch.StartNew();
            ScanResult result = new ScanResult();
            try
            {
                List<ScannedFile> files = CollectFiles(options, progress, result, cancellationToken);
                result.FilesScanned = files.Count;

                HashSet<string> alreadyGrouped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                if (options.Mode == DuplicateMatchMode.Both || options.Mode == DuplicateMatchMode.ExactContent)
                {
                    FindExactGroups(files, options, result, alreadyGrouped, progress, cancellationToken);
                }

                if (options.Mode == DuplicateMatchMode.Both || options.Mode == DuplicateMatchMode.SimilarNames)
                {
                    FindSimilarNameGroups(files, options, result, alreadyGrouped, progress, cancellationToken);
                }

                foreach (DuplicateGroup group in result.Groups)
                {
                    GroupRanker.Rank(group, ranking);
                }

                result.Groups.Sort(CompareGroups);
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
            }

            result.Elapsed = watch.Elapsed;
            Report(progress, new ScanProgress
            {
                Phase = result.Cancelled ? "Stopped" : "Done",
                FilesSeen = result.FilesScanned,
                FilesToCompare = result.FilesScanned,
                GroupsFound = result.Groups.Count
            });
            return result;
        }

        private static int CompareGroups(DuplicateGroup left, DuplicateGroup right)
        {
            int byBytes = right.DuplicateBytes.CompareTo(left.DuplicateBytes);
            if (byBytes != 0)
            {
                return byBytes;
            }
            int byCount = right.DuplicateCount.CompareTo(left.DuplicateCount);
            if (byCount != 0)
            {
                return byCount;
            }
            return string.Compare(left.TopNameText, right.TopNameText, StringComparison.CurrentCultureIgnoreCase);
        }

        // ── collecting ────────────────────────────────────────────────────────
        private List<ScannedFile> CollectFiles(
            MatchOptions options,
            IProgress<ScanProgress>? progress,
            ScanResult result,
            CancellationToken cancellationToken)
        {
            List<ScannedFile> files = new List<ScannedFile>();
            HashSet<string> allowedExtensions = options.BuildExtensionSet();

            EnumerationOptions enumeration = new EnumerationOptions
            {
                RecurseSubdirectories = options.IncludeSubfolders,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
                AttributesToSkip = options.SkipHiddenAndSystem ? FileAttributes.Hidden | FileAttributes.System : FileAttributes.None
            };

            int seen = 0;
            foreach (string root in options.Roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Directory.Exists(root))
                {
                    result.Warnings.Add("Folder not found: " + root);
                    continue;
                }

                IEnumerable<string> paths;
                try
                {
                    paths = Directory.EnumerateFiles(root, "*", enumeration);
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
                {
                    result.Warnings.Add("Could not read " + root + ": " + exception.Message);
                    continue;
                }

                IEnumerator<string> walker = paths.GetEnumerator();
                try
                {
                    while (true)
                    {
                        bool moved;
                        try
                        {
                            moved = walker.MoveNext();
                        }
                        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                        {
                            // an unreadable subfolder should not end the scan
                            result.Warnings.Add("Skipped a folder: " + exception.Message);
                            break;
                        }

                        if (!moved)
                        {
                            break;
                        }

                        string path = walker.Current;
                        seen++;
                        if (seen % ProgressEveryFiles == 0)
                        {
                            Report(progress, new ScanProgress
                            {
                                Phase = "Looking for files",
                                FilesSeen = seen,
                                GroupsFound = 0,
                                CurrentPath = path
                            });
                        }

                        if (!options.IsExtensionAllowed(path, allowedExtensions))
                        {
                            continue;
                        }

                        ScannedFile? file = CreateScannedFile(path, root, options);
                        if (file != null)
                        {
                            files.Add(file);
                        }
                    }
                }
                finally
                {
                    walker.Dispose();
                }
            }

            return files;
        }

        private static ScannedFile? CreateScannedFile(string path, string root, MatchOptions options)
        {
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists)
                {
                    return null;
                }
                if (info.Length < options.MinimumFileSizeBytes)
                {
                    return null;
                }
                if (options.SkipHiddenAndSystem && (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                {
                    return null;
                }
                if (options.MusicOnly && !FileKinds.IsMusicFile(path))
                {
                    return null;
                }

                return new ScannedFile(path, root, info.Length, info.CreationTime, info.LastWriteTime);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException || exception is NotSupportedException)
            {
                return null;
            }
        }

        // ── pass 1: same bytes ────────────────────────────────────────────────
        private void FindExactGroups(
            List<ScannedFile> files,
            MatchOptions options,
            ScanResult result,
            HashSet<string> alreadyGrouped,
            IProgress<ScanProgress>? progress,
            CancellationToken cancellationToken)
        {
            Dictionary<long, List<ScannedFile>> bySize = new Dictionary<long, List<ScannedFile>>();
            foreach (ScannedFile file in files)
            {
                if (!bySize.TryGetValue(file.SizeInBytes, out List<ScannedFile>? bucket))
                {
                    bucket = new List<ScannedFile>();
                    bySize[file.SizeInBytes] = bucket;
                }
                bucket.Add(file);
            }

            List<List<ScannedFile>> candidates = new List<List<ScannedFile>>();
            int candidateCount = 0;
            foreach (KeyValuePair<long, List<ScannedFile>> entry in bySize)
            {
                // a file size that appears once cannot have a duplicate
                if (entry.Value.Count > 1)
                {
                    candidates.Add(entry.Value);
                    candidateCount += entry.Value.Count;
                }
            }

            result.FilesCompared = candidateCount;
            if (candidates.Count == 0)
            {
                return;
            }

            HashProgress hashProgress = new HashProgress();
            foreach (List<ScannedFile> bucket in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (options.UseFastHashFirst)
                {
                    Dictionary<string, List<ScannedFile>> heads = HashBucket(bucket, true, hashProgress, cancellationToken, candidateCount, progress);
                    foreach (KeyValuePair<string, List<ScannedFile>> entry in heads)
                    {
                        // only the files whose heads agreed are worth a full read
                        if (entry.Value.Count <= 1)
                        {
                            continue;
                        }
                        Dictionary<string, List<ScannedFile>> full = HashBucket(entry.Value, false, hashProgress, cancellationToken, candidateCount, progress);
                        foreach (KeyValuePair<string, List<ScannedFile>> inner in full)
                        {
                            if (inner.Value.Count > 1)
                            {
                                AddExactGroup(inner.Value, inner.Key, result, alreadyGrouped);
                            }
                        }
                    }
                }
                else
                {
                    Dictionary<string, List<ScannedFile>> full = HashBucket(bucket, false, hashProgress, cancellationToken, candidateCount, progress);
                    foreach (KeyValuePair<string, List<ScannedFile>> entry in full)
                    {
                        if (entry.Value.Count > 1)
                        {
                            AddExactGroup(entry.Value, entry.Key, result, alreadyGrouped);
                        }
                    }
                }
            }
        }

        private static Dictionary<string, List<ScannedFile>> HashBucket(
            List<ScannedFile> bucket,
            bool partial,
            HashProgress hashProgress,
            CancellationToken cancellationToken,
            int candidateCount,
            IProgress<ScanProgress>? progress)
        {
            Dictionary<string, List<ScannedFile>> hashes = new Dictionary<string, List<ScannedFile>>(StringComparer.Ordinal);
            object gate = new object();

            ParallelOptions parallelOptions = new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1)
            };

            Parallel.ForEach(bucket, parallelOptions, file =>
            {
                string? hash = TryHash(file.FullPath, partial);
                lock (gate)
                {
                    if (hash == null)
                    {
                        return;
                    }
                    if (!hashes.TryGetValue(hash, out List<ScannedFile>? list))
                    {
                        list = new List<ScannedFile>();
                        hashes[hash] = list;
                    }
                    list.Add(file);
                }

                int current;
                lock (gate)
                {
                    hashProgress.Done++;
                    current = hashProgress.Done;
                }
                if (progress != null && current % ProgressEveryFiles == 0)
                {
                    Report(progress, new ScanProgress
                    {
                        Phase = partial ? "Comparing file heads" : "Confirming identical files",
                        FilesSeen = current,
                        FilesToCompare = candidateCount,
                        GroupsFound = 0,
                        CurrentPath = file.FileName
                    });
                }
            });

            return hashes;
        }

        private static void AddExactGroup(List<ScannedFile> members, string hash, ScanResult result, HashSet<string> alreadyGrouped)
        {
            string label = hash.Length >= 12 ? hash.Substring(0, 12) : hash;
            DuplicateGroup group = new DuplicateGroup(label, DuplicateGroupKind.ExactContent)
            {
                SimilarityPercent = 100.0,
                Note = "identical bytes (SHA-256 " + label + ")"
            };
            foreach (ScannedFile member in members)
            {
                group.Files.Add(member);
                alreadyGrouped.Add(member.FullPath);
            }
            result.Groups.Add(group);
        }

        // ── pass 2: same name, same length ────────────────────────────────────
        private void FindSimilarNameGroups(
            List<ScannedFile> files,
            MatchOptions options,
            ScanResult result,
            HashSet<string> alreadyGrouped,
            IProgress<ScanProgress>? progress,
            CancellationToken cancellationToken)
        {
            List<ScannedFile> candidates = new List<ScannedFile>();
            foreach (ScannedFile file in files)
            {
                if (!alreadyGrouped.Contains(file.FullPath))
                {
                    candidates.Add(file);
                }
            }
            if (candidates.Count < 2)
            {
                return;
            }

            int count = candidates.Count;
            string[] normalized = new string[count];
            string[][] tokens = new string[count][];
            for (int index = 0; index < count; index++)
            {
                normalized[index] = SafeNormalize(candidates[index]);
                tokens[index] = NameMatcher.Tokenize(normalized[index]).ToArray();
            }

            Dictionary<string, List<int>> postings = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (int index = 0; index < count; index++)
            {
                foreach (string token in tokens[index])
                {
                    if (!postings.TryGetValue(token, out List<int>? list))
                    {
                        list = new List<int>();
                        postings[token] = list;
                    }
                    if (list.Count < TokenPostingLimit)
                    {
                        list.Add(index);
                    }
                }
            }

            double threshold = options.NameSimilarityFraction;
            UnionFind union = new UnionFind(count);
            List<PairMatch> matches = new List<PairMatch>();
            HashSet<string> seenPairs = new HashSet<string>(StringComparer.Ordinal);
            HashSet<int> candidateScratch = new HashSet<int>();

            for (int index = 0; index < count; index++)
            {
                if (index % 50 == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Report(progress, new ScanProgress
                    {
                        Phase = "Comparing names",
                        FilesSeen = index,
                        FilesToCompare = count,
                        GroupsFound = result.Groups.Count,
                        CurrentPath = candidates[index].FileName
                    });
                }

                candidateScratch.Clear();
                foreach (string token in tokens[index])
                {
                    if (!postings.TryGetValue(token, out List<int>? list))
                    {
                        continue;
                    }
                    foreach (int other in list)
                    {
                        if (other > index)
                        {
                            candidateScratch.Add(other);
                        }
                    }
                    if (candidateScratch.Count > MaxCandidatesPerFile)
                    {
                        break;
                    }
                }

                if (candidateScratch.Count == 0)
                {
                    continue;
                }

                ScannedFile left = candidates[index];
                foreach (int other in candidateScratch)
                {
                    ScannedFile right = candidates[other];
                    if (!options.AllowDifferentExtensions && !string.Equals(left.Extension, right.Extension, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    double similarity = NameMatcher.SimilarityOfNormalized(normalized[index], normalized[other]);
                    if (similarity < ConfirmedNameFloor)
                    {
                        continue;
                    }

                    bool bothMusic = left.IsMusic && right.IsMusic;
                    bool durationConfirmed = false;
                    if (bothMusic)
                    {
                        left.EnsureMedia();
                        right.EnsureMedia();
                        if (left.Duration != null && right.Duration != null)
                        {
                            if (!DurationsAgree(left, right, options))
                            {
                                // same title, different length: a live take or a different song
                                continue;
                            }
                            durationConfirmed = true;
                        }
                    }

                    bool accepted = similarity >= threshold;
                    if (!accepted && durationConfirmed && similarity >= ConfirmedNameFloor)
                    {
                        // the length says these are the same recording even when the names drifted
                        accepted = true;
                    }
                    if (!accepted)
                    {
                        continue;
                    }

                    string pairKey = index.ToString() + "|" + other.ToString();
                    if (!seenPairs.Add(pairKey))
                    {
                        continue;
                    }

                    union.Union(index, other);
                    matches.Add(new PairMatch(index, other, similarity, durationConfirmed));
                }
            }

            Dictionary<int, List<int>> components = new Dictionary<int, List<int>>();
            Dictionary<int, double> bestSimilarity = new Dictionary<int, double>();
            Dictionary<int, bool> anyConfirmed = new Dictionary<int, bool>();
            foreach (PairMatch match in matches)
            {
                int root = union.Find(match.First);
                if (!components.TryGetValue(root, out List<int>? members))
                {
                    members = new List<int>();
                    components[root] = members;
                    bestSimilarity[root] = 0.0;
                    anyConfirmed[root] = false;
                }
                if (!members.Contains(match.First))
                {
                    members.Add(match.First);
                }
                if (!members.Contains(match.Second))
                {
                    members.Add(match.Second);
                }
                if (match.Similarity > bestSimilarity[root])
                {
                    bestSimilarity[root] = match.Similarity;
                }
                if (match.DurationConfirmed)
                {
                    anyConfirmed[root] = true;
                }
            }

            foreach (KeyValuePair<int, List<int>> entry in components)
            {
                if (entry.Value.Count < 2)
                {
                    continue;
                }

                entry.Value.Sort();
                ScannedFile first = candidates[entry.Value[0]];
                DuplicateGroup group = new DuplicateGroup(first.FileName, DuplicateGroupKind.SimilarName)
                {
                    SimilarityPercent = bestSimilarity[entry.Key] * 100.0
                };

                bool anyUnknownDuration = false;
                foreach (int memberIndex in entry.Value)
                {
                    ScannedFile member = candidates[memberIndex];
                    group.Files.Add(member);
                    alreadyGrouped.Add(member.FullPath);
                    if (member.IsMusic && member.Duration == null)
                    {
                        anyUnknownDuration = true;
                    }
                }

                if (anyConfirmed[entry.Key] && !anyUnknownDuration)
                {
                    group.Note = "names " + ValueFormat.Percent(bestSimilarity[entry.Key]) + " alike, play time matches";
                }
                else if (anyConfirmed[entry.Key])
                {
                    group.Note = "names " + ValueFormat.Percent(bestSimilarity[entry.Key]) + " alike, play time matches where known";
                }
                else if (anyUnknownDuration)
                {
                    group.Note = "names " + ValueFormat.Percent(bestSimilarity[entry.Key]) + " alike, play time unknown";
                }
                else
                {
                    group.Note = "names " + ValueFormat.Percent(bestSimilarity[entry.Key]) + " alike";
                }

                result.Groups.Add(group);
            }
        }

        /// <summary>A name the matcher trips over must cost that one file a chance to match, not the whole scan.</summary>
        private static string SafeNormalize(ScannedFile file)
        {
            try
            {
                return NameMatcher.Normalize(file.FullPath);
            }
            catch (ArgumentException)
            {
                string name = file.FileName;
                return name.ToLowerInvariant();
            }
        }

        private static bool DurationsAgree(ScannedFile left, ScannedFile right, MatchOptions options)
        {
            TimeSpan? leftDuration = left.Duration;
            TimeSpan? rightDuration = right.Duration;
            if (leftDuration == null || rightDuration == null)
            {
                return true;
            }

            TimeSpan longer = leftDuration.Value >= rightDuration.Value ? leftDuration.Value : rightDuration.Value;
            double allowed = options.DurationToleranceFor(longer);
            double difference = Math.Abs(leftDuration.Value.TotalSeconds - rightDuration.Value.TotalSeconds);
            return difference <= allowed;
        }

        // ── hashing ───────────────────────────────────────────────────────────
        private static string? TryHash(string path, bool partial)
        {
            try
            {
                using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, HashBufferBytes, FileOptions.SequentialScan))
                using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    byte[] buffer = new byte[PartialHashBytes];
                    if (partial)
                    {
                        int read = stream.Read(buffer, 0, buffer.Length);
                        if (read <= 0)
                        {
                            return null;
                        }
                        hash.AppendData(buffer, 0, read);
                        // the head alone would call two same-sized videos identical, so the tail joins in
                        if (stream.Length > PartialHashBytes * 2L)
                        {
                            stream.Seek(-PartialHashBytes, SeekOrigin.End);
                            int tail = stream.Read(buffer, 0, buffer.Length);
                            if (tail > 0)
                            {
                                hash.AppendData(buffer, 0, tail);
                            }
                        }
                    }
                    else
                    {
                        byte[] full = new byte[HashBufferBytes];
                        while (true)
                        {
                            int read = stream.Read(full, 0, full.Length);
                            if (read <= 0)
                            {
                                break;
                            }
                            hash.AppendData(full, 0, read);
                        }
                    }
                    return Convert.ToHexString(hash.GetHashAndReset());
                }
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is NotSupportedException)
            {
                return null;
            }
        }

        private static void Report(IProgress<ScanProgress>? progress, ScanProgress snapshot)
        {
            progress?.Report(snapshot);
        }

        /// <summary>A single counter shared by the hashing threads; a ref parameter cannot be captured by a lambda.</summary>
        private sealed class HashProgress
        {
            public int Done;
        }

        /// <summary>Which two files a name comparison accepted, and whether the play time backed it up.</summary>
        private readonly struct PairMatch
        {
            public PairMatch(int first, int second, double similarity, bool durationConfirmed)
            {
                First = first;
                Second = second;
                Similarity = similarity;
                DurationConfirmed = durationConfirmed;
            }

            public int First { get; }

            public int Second { get; }

            public double Similarity { get; }

            public bool DurationConfirmed { get; }
        }

        /// <summary>Disjoint sets, so A-B and B-C end up as one group of three.</summary>
        private sealed class UnionFind
        {
            private readonly int[] parents;

            private readonly int[] ranks;

            public UnionFind(int count)
            {
                parents = new int[count];
                ranks = new int[count];
                for (int index = 0; index < count; index++)
                {
                    parents[index] = index;
                }
            }

            public int Find(int item)
            {
                int root = item;
                while (parents[root] != root)
                {
                    root = parents[root];
                }
                while (parents[item] != root)
                {
                    int next = parents[item];
                    parents[item] = root;
                    item = next;
                }
                return root;
            }

            public void Union(int left, int right)
            {
                int leftRoot = Find(left);
                int rightRoot = Find(right);
                if (leftRoot == rightRoot)
                {
                    return;
                }
                if (ranks[leftRoot] < ranks[rightRoot])
                {
                    parents[leftRoot] = rightRoot;
                    return;
                }
                parents[rightRoot] = leftRoot;
                if (ranks[leftRoot] == ranks[rightRoot])
                {
                    ranks[leftRoot]++;
                }
            }
        }
    }
}
