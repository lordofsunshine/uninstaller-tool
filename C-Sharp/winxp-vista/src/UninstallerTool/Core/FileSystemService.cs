using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UninstallerTool.Infrastructure;
using UninstallerTool.Models;

namespace UninstallerTool.Core
{
    internal enum FileRemovalStatus
    {
        Missing,
        Removed,
        Failed
    }

    internal sealed class FileRemovalOutcome
    {
        public FileRemovalOutcome(FileRemovalStatus status, string error = null)
        {
            Status = status;
            Error = error ?? string.Empty;
        }

        public FileRemovalStatus Status { get; }

        public string Error { get; }
    }

    internal static class FileSystemService
    {
        private sealed class ScannedFileComparer : IComparer<ScannedFile>
        {
            public int Compare(ScannedFile left, ScannedFile right)
            {
                var size = left.Size.CompareTo(right.Size);
                return size != 0 ? size : StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path);
            }
        }

        private static readonly IComparer<ScannedFile> FileComparer = new ScannedFileComparer();

        public static IEnumerable<ScannedFile> IterFiles(string directory, Func<bool> cancelled)
        {
            if (!Safety.IsSafeProgramDirectory(directory))
            {
                yield break;
            }

            var stack = new Stack<string>();
            stack.Push(Safety.AbsolutePath(directory));

            while (stack.Count > 0)
            {
                if (cancelled != null && cancelled())
                {
                    yield break;
                }

                var current = stack.Pop();
                if (Safety.IsReparsePoint(current))
                {
                    continue;
                }

                foreach (var child in EnumerateSafely(current, true))
                {
                    if (!Safety.IsReparsePoint(child))
                    {
                        stack.Push(child);
                    }
                }

                foreach (var file in EnumerateSafely(current, false))
                {
                    if (cancelled != null && cancelled())
                    {
                        yield break;
                    }

                    if (Safety.IsReparsePoint(file))
                    {
                        continue;
                    }

                    long size;
                    try
                    {
                        size = new FileInfo(file).Length;
                    }
                    catch (IOException)
                    {
                        continue;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        continue;
                    }
                    catch (System.Security.SecurityException)
                    {
                        continue;
                    }

                    yield return new ScannedFile(file, size);
                }
            }
        }

        public static FileScan ScanDirectory(string directory, int topN, Func<bool> cancelled)
        {
            var result = new FileScan();
            if (!Safety.IsSafeProgramDirectory(directory) || topN <= 0)
            {
                return result;
            }

            var absolute = Safety.AbsolutePath(directory);
            result.Directories.Add(absolute);
            var topFiles = new SortedSet<ScannedFile>(FileComparer);

            foreach (var file in IterFiles(directory, cancelled))
            {
                result.TotalCount++;
                result.TotalSize += file.Size;
                AddTopFile(topFiles, file, topN);
            }

            result.Files = topFiles.Reverse().ToList();
            result.Truncated = result.TotalCount > topN;
            result.Cancelled = cancelled != null && cancelled();
            return result;
        }

        public static FileScan MergeScans(IEnumerable<FileScan> scans, int topN)
        {
            var merged = new FileScan();
            if (topN <= 0)
            {
                return merged;
            }

            var topFiles = new SortedSet<ScannedFile>(FileComparer);
            foreach (var scan in scans ?? Enumerable.Empty<FileScan>())
            {
                merged.TotalCount += scan.TotalCount;
                merged.TotalSize += scan.TotalSize;
                merged.Directories.AddRange(scan.Directories);
                merged.Truncated |= scan.Truncated;
                merged.Cancelled |= scan.Cancelled;
                foreach (var file in scan.Files)
                {
                    AddTopFile(topFiles, file, topN);
                }
            }

            merged.Files = topFiles.Reverse().ToList();
            merged.Truncated |= merged.TotalCount > topN;
            return merged;
        }

        public static List<string> FindProgramDirectories(string programName, string publisher)
        {
            var name = Formatting.NormalizeName(programName);
            var publisherName = Formatting.NormalizeName(publisher);
            if (name.Length == 0)
            {
                return new List<string>();
            }

            var matches = new List<string>();
            foreach (var location in Safety.ProgramRoots())
            {
                foreach (var child in EnumerateSafely(location, true))
                {
                    if (Safety.IsReparsePoint(child))
                    {
                        continue;
                    }

                    var entryName = Formatting.NormalizeName(Path.GetFileName(child));
                    if (entryName == name)
                    {
                        matches.Add(child);
                        continue;
                    }

                    if (publisherName.Length == 0 || entryName != publisherName)
                    {
                        continue;
                    }

                    foreach (var grandchild in EnumerateSafely(child, true))
                    {
                        if (!Safety.IsReparsePoint(grandchild) &&
                            Formatting.NormalizeName(Path.GetFileName(grandchild)) == name)
                        {
                            matches.Add(grandchild);
                        }
                    }
                }
            }

            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var match in matches)
            {
                var normalized = Safety.NormalizePath(match);
                if (normalized.Length == 0 || !seen.Add(normalized) || !Safety.IsSafeProgramDirectory(normalized))
                {
                    continue;
                }

                result.Add(Safety.AbsolutePath(match));
            }

            return result;
        }

        public static FileScan ScanProgramFiles(ProgramEntry program, int topN, Func<bool> cancelled)
        {
            if (Safety.IsSafeProgramDirectory(program.InstallLocation))
            {
                return ScanDirectory(program.InstallLocation, topN, cancelled);
            }

            var scans = new List<FileScan>();
            foreach (var directory in FindProgramDirectories(program.Name, program.Publisher))
            {
                if (cancelled != null && cancelled())
                {
                    break;
                }

                scans.Add(ScanDirectory(directory, topN, cancelled));
            }

            return MergeScans(scans, topN);
        }

        public static long MeasureDirectorySize(string directory, Func<bool> cancelled)
        {
            if (!Safety.IsSafeProgramDirectory(directory))
            {
                return 0;
            }

            long total = 0;
            foreach (var file in IterFiles(directory, cancelled))
            {
                total += file.Size;
            }

            return total;
        }

        public static long DirectoryStamp(string directory)
        {
            var root = Safety.NormalizePath(directory);
            if (root.Length == 0 || !Directory.Exists(root) || Safety.IsReparsePoint(root))
            {
                return 0;
            }

            unchecked
            {
                long hash = 1469598103934665603L;
                var stack = new Stack<string>();
                stack.Push(root);
                var visited = 0;

                while (stack.Count > 0)
                {
                    var current = stack.Pop();
                    if (++visited > 20000 || Safety.IsReparsePoint(current))
                    {
                        return 0;
                    }

                    DateTime modified;
                    try
                    {
                        modified = Directory.GetLastWriteTimeUtc(current);
                    }
                    catch (IOException)
                    {
                        return 0;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return 0;
                    }
                    catch (System.Security.SecurityException)
                    {
                        return 0;
                    }

                    hash = Mix(hash, current);
                    hash = (hash ^ modified.Ticks) * 1099511628211L;

                    IEnumerator<string> files = null;
                    try
                    {
                        files = Directory.EnumerateFiles(current).GetEnumerator();
                    }
                    catch (IOException)
                    {
                        return 0;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return 0;
                    }
                    catch (System.Security.SecurityException)
                    {
                        return 0;
                    }

                    using (files)
                    {
                        while (true)
                        {
                            bool moved;
                            string file = null;
                            try
                            {
                                moved = files.MoveNext();
                                if (moved)
                                {
                                    file = files.Current;
                                }
                            }
                            catch (IOException)
                            {
                                return 0;
                            }
                            catch (UnauthorizedAccessException)
                            {
                                return 0;
                            }
                            catch (System.Security.SecurityException)
                            {
                                return 0;
                            }

                            if (!moved)
                            {
                                break;
                            }

                            if (Safety.IsReparsePoint(file))
                            {
                                continue;
                            }

                            try
                            {
                                var info = new FileInfo(file);
                                hash = Mix(hash, file);
                                hash = (hash ^ info.Length) * 1099511628211L;
                                hash = (hash ^ info.LastWriteTimeUtc.Ticks) * 1099511628211L;
                            }
                            catch (IOException)
                            {
                                return 0;
                            }
                            catch (UnauthorizedAccessException)
                            {
                                return 0;
                            }
                            catch (System.Security.SecurityException)
                            {
                                return 0;
                            }
                        }
                    }

                    IEnumerator<string> directories = null;
                    try
                    {
                        directories = Directory.EnumerateDirectories(current).GetEnumerator();
                    }
                    catch (IOException)
                    {
                        return 0;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return 0;
                    }
                    catch (System.Security.SecurityException)
                    {
                        return 0;
                    }

                    using (directories)
                    {
                        while (true)
                        {
                            bool moved;
                            string child = null;
                            try
                            {
                                moved = directories.MoveNext();
                                if (moved)
                                {
                                    child = directories.Current;
                                }
                            }
                            catch (IOException)
                            {
                                return 0;
                            }
                            catch (UnauthorizedAccessException)
                            {
                                return 0;
                            }
                            catch (System.Security.SecurityException)
                            {
                                return 0;
                            }

                            if (!moved)
                            {
                                break;
                            }

                            if (Safety.IsReparsePoint(child))
                            {
                                continue;
                            }

                            stack.Push(child);
                        }
                    }
                }

                return hash == 0 ? 1 : hash;
            }
        }

        public static FileRemovalOutcome RemoveFile(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return new FileRemovalOutcome(FileRemovalStatus.Missing);
            }

            if (Safety.IsReparsePoint(path))
            {
                try
                {
                    DeleteLink(path);
                    return Exists(path)
                        ? new FileRemovalOutcome(FileRemovalStatus.Failed, "The reparse point still exists after deletion")
                        : new FileRemovalOutcome(FileRemovalStatus.Removed);
                }
                catch (Exception exception) when (exception is IOException ||
                                                 exception is UnauthorizedAccessException ||
                                                 exception is System.Security.SecurityException)
                {
                    return new FileRemovalOutcome(FileRemovalStatus.Failed, exception.Message);
                }
            }

            try
            {
                if (!NativeMethods.SendToRecycleBin(path))
                {
                    return new FileRemovalOutcome(
                        FileRemovalStatus.Failed,
                        "The file could not be moved to the Recycle Bin; it was left in place");
                }

                return Exists(path)
                    ? new FileRemovalOutcome(FileRemovalStatus.Failed, "The file still exists after being sent to the Recycle Bin")
                    : new FileRemovalOutcome(FileRemovalStatus.Removed);
            }
            catch (Exception exception) when (exception is IOException ||
                                             exception is UnauthorizedAccessException ||
                                             exception is System.ComponentModel.Win32Exception ||
                                             exception is System.Security.SecurityException ||
                                             exception is ArgumentException ||
                                             exception is NotSupportedException)
            {
                return new FileRemovalOutcome(FileRemovalStatus.Failed, exception.Message);
            }
        }

        public static (bool Removed, List<string> Errors) RemoveTree(string path)
        {
            var errors = new List<string>();
            var removed = RemoveTreeInner(path, errors);
            return (removed, errors);
        }

        private static bool RemoveTreeInner(string path, List<string> errors)
        {
            var normalized = Safety.NormalizePath(path);
            if (normalized.Length == 0)
            {
                errors.Add(path + ": invalid path");
                return false;
            }

            if (!File.Exists(normalized) && !Directory.Exists(normalized))
            {
                return true;
            }

            if (Safety.IsReparsePoint(normalized))
            {
                var linkResult = RemoveFile(normalized);
                if (linkResult.Status == FileRemovalStatus.Failed)
                {
                    errors.Add(path + ": " + linkResult.Error);
                    return false;
                }

                return true;
            }

            if (File.Exists(normalized))
            {
                var fileResult = RemoveFile(normalized);
                if (fileResult.Status == FileRemovalStatus.Failed)
                {
                    errors.Add(path + ": " + fileResult.Error);
                    return false;
                }

                return true;
            }

            var removed = true;
            IEnumerator<string> enumerator = null;
            try
            {
                enumerator = Directory.EnumerateFileSystemEntries(normalized).GetEnumerator();
                while (true)
                {
                    bool moved;
                    string child = null;
                    try
                    {
                        moved = enumerator.MoveNext();
                        if (moved)
                        {
                            child = enumerator.Current;
                        }
                    }
                    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is System.Security.SecurityException)
                    {
                        errors.Add(path + ": " + exception.Message);
                        removed = false;
                        break;
                    }

                    if (!moved)
                    {
                        break;
                    }

                    if (!RemoveTreeInner(child, errors))
                    {
                        removed = false;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is System.Security.SecurityException)
            {
                errors.Add(path + ": " + exception.Message);
                return false;
            }
            finally
            {
                enumerator?.Dispose();
            }

            if (!removed)
            {
                return false;
            }

            if (Safety.IsReparsePoint(normalized))
            {
                var linkResult = RemoveFile(normalized);
                if (linkResult.Status == FileRemovalStatus.Failed)
                {
                    errors.Add(path + ": " + linkResult.Error);
                    return false;
                }

                return linkResult.Status == FileRemovalStatus.Removed || linkResult.Status == FileRemovalStatus.Missing;
            }

            try
            {
                if (!NativeMethods.SendToRecycleBin(normalized))
                {
                    errors.Add(path + ": directory could not be moved to the Recycle Bin and was left in place");
                    return false;
                }

                return !Directory.Exists(normalized) && !File.Exists(normalized);
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }
            catch (Exception exception) when (exception is IOException ||
                                             exception is UnauthorizedAccessException ||
                                             exception is System.Security.SecurityException ||
                                             exception is ArgumentException ||
                                             exception is NotSupportedException)
            {
                errors.Add(path + ": " + exception.Message + "; directory was left in place");
                return false;
            }
        }

        private static IEnumerable<string> EnumerateSafely(string directory, bool directories)
        {
            IEnumerator<string> enumerator = null;
            try
            {
                var source = directories
                    ? Directory.EnumerateDirectories(directory)
                    : Directory.EnumerateFiles(directory);
                enumerator = source.GetEnumerator();
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is System.Security.SecurityException)
            {
                enumerator = null;
            }

            if (enumerator == null)
            {
                yield break;
            }

            try
            {
                while (true)
                {
                    bool moved = false;
                    bool failed = false;
                    string current = null;
                    try
                    {
                        moved = enumerator.MoveNext();
                        if (moved)
                        {
                            current = enumerator.Current;
                        }
                    }
                    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is System.Security.SecurityException)
                    {
                        failed = true;
                    }

                    if (failed || !moved)
                    {
                        yield break;
                    }

                    yield return current;
                }
            }
            finally
            {
                enumerator.Dispose();
            }
        }

        private static void AddTopFile(SortedSet<ScannedFile> files, ScannedFile candidate, int limit)
        {
            files.Add(candidate);
            if (files.Count > limit)
            {
                files.Remove(files.Min);
            }
        }

        private static long Mix(long hash, string value)
        {
            unchecked
            {
                foreach (var character in value)
                {
                    hash = (hash ^ character) * 1099511628211L;
                }

                return hash;
            }
        }

        private static bool Exists(string path)
        {
            return File.Exists(path) || Directory.Exists(path);
        }

        private static void DeleteLink(string path)
        {
            if (Directory.Exists(path) && !File.Exists(path))
            {
                Directory.Delete(path, false);
                return;
            }

            File.Delete(path);
        }
    }
}
