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

        /// <summary>With the play time confirmed, a name this close is enough to call it the same recording.</summary>
        private const double RelaxedNameFloor = 0.75;

        /// <summary>A newcomer may sit this far below the threshold from the older copies and still join them.</summary>
        private const double MemberSlack = 0.05;

        /// <summary>No name-based group grows past this; a larger one is a sign the names are too generic.</summary>
        private const int SimilarGroupLimit = 40;

        private const int MaxCandidateClusters = 400;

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
        /// <summary>
        /// Groups by name without letting the groups chain into one another. A file joins a cluster only when it
        /// looks like the copy that started the cluster *and* like every copy already inside it; linking on the
        /// single best neighbour instead would let A~B and B~C drag C into A's group, which is how a whole music
        /// library ends up as one "duplicate" group.
        /// </summary>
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

            double threshold = options.NameSimilarityFraction;
            // a newcomer has to be nearly as close to the older copies as to the one that started the cluster
            double memberFloor = Math.Max(ConfirmedNameFloor, threshold - MemberSlack);

            Dictionary<string, List<int>> postings = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            List<NameCluster> clusters = new List<NameCluster>();
            HashSet<int> nearby = new HashSet<int>();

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

                ScannedFile file = candidates[index];
                bool fileIsMusic = file.IsMusic;
                bool fileDurationKnown = false;
                double fileSeconds = 0.0;
                if (fileIsMusic)
                {
                    file.EnsureMedia();
                    if (file.Duration != null)
                    {
                        fileSeconds = file.Duration.Value.TotalSeconds;
                        fileDurationKnown = true;
                    }
                }

                nearby.Clear();
                foreach (string token in tokens[index])
                {
                    if (!postings.TryGetValue(token, out List<int>? list))
                    {
                        continue;
                    }
                    foreach (int clusterIndex in list)
                    {
                        if (clusters[clusterIndex].Members.Count < SimilarGroupLimit)
                        {
                            nearby.Add(clusterIndex);
                        }
                    }
                    if (nearby.Count > MaxCandidateClusters)
                    {
                        break;
                    }
                }

                NameCluster? bestCluster = null;
                double bestSimilarity = 0.0;
                bool bestConfirmed = false;

                foreach (int clusterIndex in nearby)
                {
                    NameCluster cluster = clusters[clusterIndex];
                    double similarity = NameMatcher.SimilarityOfNormalized(normalized[index], normalized[cluster.Representative]);
                    if (similarity < ConfirmedNameFloor)
                    {
                        continue;
                    }

                    bool lengthConfirmed = false;
                    if (fileIsMusic && fileDurationKnown && !cluster.AnyUnknownDuration)
                    {
                        double tolerance = options.DurationToleranceFor(TimeSpan.FromSeconds(Math.Max(cluster.MaxSeconds, fileSeconds)));
                        if (Math.Abs(fileSeconds - cluster.MinSeconds) > tolerance
                            || Math.Abs(fileSeconds - cluster.MaxSeconds) > tolerance)
                        {
                            // the play time says these are different recordings, whatever the names look like
                            continue;
                        }
                        lengthConfirmed = true;
                    }

                    if (!(similarity >= threshold || (lengthConfirmed && similarity >= RelaxedNameFloor)))
                    {
                        continue;
                    }

                    bool looksLikeEveryMember = true;
                    foreach (int member in cluster.Members)
                    {
                        if (NameMatcher.SimilarityOfNormalized(normalized[index], normalized[member]) < memberFloor)
                        {
                            looksLikeEveryMember = false;
                            break;
                        }
                    }
                    if (!looksLikeEveryMember)
                    {
                        continue;
                    }

                    if (bestCluster == null || similarity > bestSimilarity)
                    {
                        bestCluster = cluster;
                        bestSimilarity = similarity;
                        bestConfirmed = lengthConfirmed;
                    }
                }

                if (bestCluster == null)
                {
                    NameCluster fresh = new NameCluster(index);
                    if (fileDurationKnown)
                    {
                        fresh.MinSeconds = fileSeconds;
                        fresh.MaxSeconds = fileSeconds;
                    }
                    else
                    {
                        fresh.AnyUnknownDuration = true;
                    }
                    clusters.Add(fresh);

                    // only the cluster's first file is indexed: that is the copy a newcomer is measured against
                    foreach (string token in tokens[index])
                    {
                        if (!postings.TryGetValue(token, out List<int>? list))
                        {
                            list = new List<int>();
                            postings[token] = list;
                        }
                        if (list.Count < TokenPostingLimit)
                        {
                            list.Add(clusters.Count - 1);
                        }
                    }
                    continue;
                }

                bestCluster.Members.Add(index);
                if (fileDurationKnown)
                {
                    bestCluster.MinSeconds = Math.Min(bestCluster.MinSeconds, fileSeconds);
                    bestCluster.MaxSeconds = Math.Max(bestCluster.MaxSeconds, fileSeconds);
                }
                else
                {
                    bestCluster.AnyUnknownDuration = true;
                }
                if (bestConfirmed)
                {
                    bestCluster.AnyDurationConfirmed = true;
                }
                if (bestSimilarity > bestCluster.BestSimilarity)
                {
                    bestCluster.BestSimilarity = bestSimilarity;
                }
            }

            foreach (NameCluster cluster in clusters)
            {
                if (cluster.Members.Count < 2)
                {
                    continue;
                }

                ScannedFile representative = candidates[cluster.Representative];
                DuplicateGroup group = new DuplicateGroup(representative.FileName, DuplicateGroupKind.SimilarName)
                {
                    SimilarityPercent = cluster.BestSimilarity * 100.0
                };

                bool anyUnknownDuration = false;
                foreach (int memberIndex in cluster.Members)
                {
                    ScannedFile member = candidates[memberIndex];
                    group.Files.Add(member);
                    alreadyGrouped.Add(member.FullPath);
                    if (member.IsMusic && member.Duration == null)
                    {
                        anyUnknownDuration = true;
                    }
                }

                string note = "names " + ValueFormat.Percent(cluster.BestSimilarity) + " alike";
                if (cluster.AnyDurationConfirmed)
                {
                    note += anyUnknownDuration ? ", play time matches where known" : ", play time matches";
                }
                else if (anyUnknownDuration)
                {
                    note += ", play time unknown";
                }
                if (cluster.Members.Count >= SimilarGroupLimit)
                {
                    note += ", capped at " + SimilarGroupLimit + " files";
                }
                group.Note = note;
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
                return file.FileName.ToLowerInvariant();
            }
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

        /// <summary>One name-based group while it is being built: the copy it started from, and its members.</summary>
        private sealed class NameCluster
        {
            public NameCluster(int representative)
            {
                Representative = representative;
                Members.Add(representative);
            }

            public int Representative { get; }

            public List<int> Members { get; } = new List<int>();

            public double MinSeconds { get; set; } = double.MaxValue;

            public double MaxSeconds { get; set; } = double.MinValue;

            public bool AnyUnknownDuration { get; set; }

            public bool AnyDurationConfirmed { get; set; }

            public double BestSimilarity { get; set; }
        }

    }
}
