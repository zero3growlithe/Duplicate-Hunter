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
        /// <summary>
        /// Groups the files whose names are close enough. Copies that the byte pass already paired up are not left
        /// out: every byte-identical group becomes the seed of a cluster, and two of those seeds merge when they
        /// describe the same track - so one song in two containers ends up as one group, not two.
        /// </summary>
        private void FindSimilarNameGroups(
            List<ScannedFile> files,
            MatchOptions options,
            ScanResult result,
            HashSet<string> alreadyGrouped,
            IProgress<ScanProgress>? progress,
            CancellationToken cancellationToken)
        {
            int count = files.Count;
            if (count < 2)
            {
                return;
            }

            string[] normalized = new string[count];
            string[][] tokens = new string[count][];
            Dictionary<string, int> indexByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < count; index++)
            {
                normalized[index] = SafeNormalize(files[index]);
                tokens[index] = NameMatcher.Tokenize(normalized[index]).ToArray();
                indexByPath[files[index].FullPath] = index;
            }

            double threshold = options.NameSimilarityFraction;
            // a newcomer has to be nearly as close to the older copies as to the one that started the cluster
            double memberFloor = Math.Max(ConfirmedNameFloor, threshold - MemberSlack);

            Dictionary<string, List<int>> postings = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            List<NameCluster> clusters = new List<NameCluster>();
            HashSet<NameCluster> nearby = new HashSet<NameCluster>();

            SeedClustersFromExactGroups(files, result, indexByPath, tokens, clusters, postings);
            MergeSeedClusters(clusters, files, normalized, options, threshold, memberFloor);

            for (int index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ScannedFile file = files[index];
                if (alreadyGrouped.Contains(file.FullPath))
                {
                    // it already sits in a byte-identical group, and that group is one of the seeds above
                    continue;
                }

                if (index % 50 == 0)
                {
                    Report(progress, new ScanProgress
                    {
                        Phase = "Comparing names",
                        FilesSeen = index,
                        FilesToCompare = count,
                        GroupsFound = result.Groups.Count,
                        CurrentPath = file.FileName
                    });
                }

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
                        // a merged seed hands its newcomers to the cluster that absorbed it
                        NameCluster cluster = clusters[clusterIndex];
                        while (cluster.AbsorbedInto != null)
                        {
                            cluster = cluster.AbsorbedInto;
                        }
                        if (cluster.Members.Count < SimilarGroupLimit)
                        {
                            nearby.Add(cluster);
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

                foreach (NameCluster cluster in nearby)
                {
                    if (!options.AllowDifferentExtensions
                        && !string.Equals(file.Extension, files[cluster.Representative].Extension, StringComparison.OrdinalIgnoreCase))
                    {
                        // the option says only the same container may pair up
                        continue;
                    }

                    double similarity = NameMatcher.SimilarityOfNormalized(normalized[index], normalized[cluster.Representative]);
                    if (similarity < ConfirmedNameFloor)
                    {
                        continue;
                    }

                    bool lengthConfirmed = false;
                    if (fileIsMusic && fileDurationKnown && !cluster.AnyUnknownDuration && HasDuration(cluster))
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
                    IndexCluster(postings, tokens[index], clusters.Count - 1);
                    continue;
                }

                bestCluster.Members.Add(index);
                bestCluster.Newcomers++;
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
                if (cluster.AbsorbedInto != null)
                {
                    // its files are in the cluster that took it over
                    continue;
                }
                if (cluster.Members.Count < 2 || cluster.Members.Count <= cluster.SeedCount)
                {
                    // nothing joined it: a byte-identical seed stays exactly the group it already was
                    continue;
                }

                ScannedFile representative = files[cluster.Representative];
                bool grewFromExactCopies = cluster.SeededGroup != null;
                if (cluster.SeededGroup != null)
                {
                    // the merged group replaces the byte-identical ones, it does not sit next to them
                    result.Groups.Remove(cluster.SeededGroup);
                }
                foreach (DuplicateGroup swallowed in cluster.AbsorbedGroups)
                {
                    result.Groups.Remove(swallowed);
                }

                DuplicateGroup group = new DuplicateGroup(representative.FileName, DuplicateGroupKind.SimilarName)
                {
                    SimilarityPercent = cluster.BestSimilarity * 100.0
                };

                bool anyUnknownDuration = false;
                foreach (int memberIndex in cluster.Members)
                {
                    ScannedFile member = files[memberIndex];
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
                if (grewFromExactCopies)
                {
                    note = "identical copies + " + note;
                }
                if (cluster.Members.Count >= SimilarGroupLimit)
                {
                    note += ", capped at " + SimilarGroupLimit + " files";
                }
                group.Note = note;
                result.Groups.Add(group);
            }
        }

        /// <summary>
        /// Turns every byte-identical group into a starting cluster, so files that the byte pass already paired up
        /// can still be joined by the files that only share the track's name.
        /// </summary>
        private static void SeedClustersFromExactGroups(
            List<ScannedFile> files,
            ScanResult result,
            Dictionary<string, int> indexByPath,
            string[][] tokens,
            List<NameCluster> clusters,
            Dictionary<string, List<int>> postings)
        {
            foreach (DuplicateGroup exact in result.Groups)
            {
                if (exact.Kind != DuplicateGroupKind.ExactContent || exact.Files.Count < 2)
                {
                    continue;
                }

                List<int> memberIndexes = new List<int>();
                bool complete = true;
                foreach (ScannedFile member in exact.Files)
                {
                    if (!indexByPath.TryGetValue(member.FullPath, out int memberIndex))
                    {
                        complete = false;
                        break;
                    }
                    memberIndexes.Add(memberIndex);
                }
                if (!complete || memberIndexes.Count < 2)
                {
                    continue;
                }

                NameCluster seed = new NameCluster(memberIndexes[0]);
                seed.SeededGroup = exact;
                seed.SeedCount = memberIndexes.Count;
                for (int position = 1; position < memberIndexes.Count; position++)
                {
                    seed.Members.Add(memberIndexes[position]);
                }

                foreach (int memberIndex in memberIndexes)
                {
                    ScannedFile member = files[memberIndex];
                    if (!member.IsMusic)
                    {
                        continue;
                    }
                    member.EnsureMedia();
                    if (member.Duration == null)
                    {
                        seed.AnyUnknownDuration = true;
                        continue;
                    }
                    double seconds = member.Duration.Value.TotalSeconds;
                    seed.MinSeconds = Math.Min(seed.MinSeconds, seconds);
                    seed.MaxSeconds = Math.Max(seed.MaxSeconds, seconds);
                }

                clusters.Add(seed);
                IndexCluster(postings, tokens[seed.Representative], clusters.Count - 1);
            }
        }

        /// <summary>
        /// Joins two byte-identical groups when they are the same track: the same rules as a newcomer joining,
        /// applied in both directions, so nothing chains.
        /// </summary>
        private static void MergeSeedClusters(
            List<NameCluster> clusters,
            List<ScannedFile> files,
            string[] normalized,
            MatchOptions options,
            double threshold,
            double memberFloor)
        {
            foreach (NameCluster left in clusters)
            {
                if (left.SeededGroup == null || left.AbsorbedInto != null)
                {
                    continue;
                }

                foreach (NameCluster right in clusters)
                {
                    if (ReferenceEquals(left, right) || right.SeededGroup == null || right.AbsorbedInto != null)
                    {
                        continue;
                    }
                    if (left.Members.Count + right.Members.Count > SimilarGroupLimit)
                    {
                        continue;
                    }
                    if (!options.AllowDifferentExtensions
                        && !string.Equals(files[left.Representative].Extension, files[right.Representative].Extension, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    double similarity = NameMatcher.SimilarityOfNormalized(normalized[left.Representative], normalized[right.Representative]);
                    if (similarity < ConfirmedNameFloor)
                    {
                        continue;
                    }

                    bool durationConfirmed = false;
                    if (HasDuration(left) && HasDuration(right))
                    {
                        double tolerance = options.DurationToleranceFor(TimeSpan.FromSeconds(Math.Max(left.MaxSeconds, right.MaxSeconds)));
                        double span = Math.Max(left.MaxSeconds, right.MaxSeconds) - Math.Min(left.MinSeconds, right.MinSeconds);
                        if (span > tolerance)
                        {
                            // the play time says these are different recordings
                            continue;
                        }
                        durationConfirmed = true;
                    }

                    if (!(similarity >= threshold || (durationConfirmed && similarity >= RelaxedNameFloor)))
                    {
                        continue;
                    }

                    bool everyMemberAgrees = true;
                    foreach (int member in right.Members)
                    {
                        if (NameMatcher.SimilarityOfNormalized(normalized[left.Representative], normalized[member]) < memberFloor)
                        {
                            everyMemberAgrees = false;
                            break;
                        }
                    }
                    if (everyMemberAgrees)
                    {
                        foreach (int member in left.Members)
                        {
                            if (NameMatcher.SimilarityOfNormalized(normalized[right.Representative], normalized[member]) < memberFloor)
                            {
                                everyMemberAgrees = false;
                                break;
                            }
                        }
                    }
                    if (!everyMemberAgrees)
                    {
                        continue;
                    }

                    foreach (int member in right.Members)
                    {
                        left.Members.Add(member);
                    }
                    if (HasDuration(right))
                    {
                        left.MinSeconds = Math.Min(left.MinSeconds, right.MinSeconds);
                        left.MaxSeconds = Math.Max(left.MaxSeconds, right.MaxSeconds);
                    }
                    left.AnyUnknownDuration = left.AnyUnknownDuration || right.AnyUnknownDuration;
                    left.AnyDurationConfirmed = left.AnyDurationConfirmed || right.AnyDurationConfirmed || durationConfirmed;
                    left.AbsorbedGroups.Add(right.SeededGroup);
                    right.AbsorbedInto = left;
                    if (similarity > left.BestSimilarity)
                    {
                        left.BestSimilarity = similarity;
                    }
                }
            }
        }

        private static bool HasDuration(NameCluster cluster)
        {
            return cluster.MinSeconds <= cluster.MaxSeconds;
        }

        private static void IndexCluster(Dictionary<string, List<int>> postings, string[] clusterTokens, int clusterIndex)
        {
            foreach (string token in clusterTokens)
            {
                if (!postings.TryGetValue(token, out List<int>? list))
                {
                    list = new List<int>();
                    postings[token] = list;
                }
                if (list.Count < TokenPostingLimit)
                {
                    list.Add(clusterIndex);
                }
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

            /// <summary>How many files joined after the cluster was started; a seed that gained none is left alone.</summary>
            public int Newcomers { get; set; }

            /// <summary>Members that came from byte-identical groups; more than this means the cluster grew.</summary>
            public int SeedCount { get; set; }

            /// <summary>The byte-identical group this cluster grew out of, if any; it is replaced by the merged group.</summary>
            public DuplicateGroup? SeededGroup { get; set; }

            /// <summary>Byte-identical groups this cluster took over; they must not be shown twice.</summary>
            public List<DuplicateGroup> AbsorbedGroups { get; } = new List<DuplicateGroup>();

            /// <summary>Set on a seed that was taken over by another seed, so it is neither compared nor shown.</summary>
            public NameCluster? AbsorbedInto { get; set; }
        }

    }
}
