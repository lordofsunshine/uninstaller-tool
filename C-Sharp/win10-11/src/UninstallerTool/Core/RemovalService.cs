using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UninstallerTool.Infrastructure;
using UninstallerTool.Models;

namespace UninstallerTool.Core
{
    internal static class RemovalService
    {
        public static RemovalResult RemoveLeftovers(Leftovers leftovers, string backupDirectory = null)
        {
            var result = new RemovalResult();
            if (leftovers == null)
            {
                result.Errors.Add("No cleanup selection was provided");
                return result;
            }

            var roots = Safety.RemovalRoots();
            var selectedFiles = leftovers.Files ?? new List<string>();
            result.LockingProcesses.AddRange(RestartManagerService.GetLockingProcesses(selectedFiles));
            foreach (var path in selectedFiles)
            {
                RemovePath(path, roots, result);
            }

            if (leftovers.Registry != null && leftovers.Registry.Count > 0)
            {
                var directory = string.IsNullOrWhiteSpace(backupDirectory)
                    ? AppPaths.BackupDirectory
                    : backupDirectory;
                foreach (var entry in leftovers.Registry)
                {
                    RemoveRegistryEntry(entry, result, directory);
                }
            }

            Log.Info(string.Format(
                "Removal finished: {0} file locations, {1} registry keys, {2} errors",
                result.RemovedFiles,
                result.RemovedRegistry,
                result.Errors.Count));
            return result;
        }

        private static void RemovePath(string path, string[] roots, RemovalResult result)
        {
            var normalized = Safety.NormalizePath(path);
            if (normalized.Length == 0)
            {
                result.Errors.Add("Skipped invalid path: " + path);
                return;
            }

            if (!Directory.Exists(normalized) && !File.Exists(normalized))
            {
                return;
            }

            if (!Safety.IsSafeRemovalPath(normalized, roots))
            {
                result.Errors.Add("Skipped unsafe path: " + path);
                Log.Warn("Skipped unsafe leftover path: " + path);
                return;
            }

            if (Directory.Exists(normalized) && !Safety.IsReparsePoint(normalized))
            {
                var tree = FileSystemService.RemoveTree(normalized);
                if (tree.Removed)
                {
                    result.RemovedFiles++;
                }

                result.Errors.AddRange(tree.Errors);
                return;
            }

            var outcome = FileSystemService.RemoveFile(normalized);
            switch (outcome.Status)
            {
                case FileRemovalStatus.Removed:
                    result.RemovedFiles++;
                    break;
                case FileRemovalStatus.Failed:
                    result.Errors.Add("Could not remove " + path + ": " + outcome.Error);
                    break;
            }
        }

        private static void RemoveRegistryEntry(RegistryEntry entry, RemovalResult result, string directory)
        {
            if (entry == null || !RegistrySnapshot.IsSafeEntry(entry))
            {
                result.Errors.Add("Skipped unsafe registry key: " + (entry == null ? "(null)" : entry.Path));
                return;
            }

            string backup;
            try
            {
                backup = RegistrySnapshot.ExportKey(entry, directory);
            }
            catch (IOException exception)
            {
                result.Errors.Add("Could not back up " + entry.Path + ": " + exception.Message);
                return;
            }
            catch (UnauthorizedAccessException exception)
            {
                result.Errors.Add("Could not back up " + entry.Path + ": " + exception.Message);
                return;
            }
            catch (System.Security.SecurityException exception)
            {
                result.Errors.Add("Could not back up " + entry.Path + ": " + exception.Message);
                return;
            }

            result.Backups.Add(backup);

            try
            {
                RegistrySnapshot.DeleteEntry(entry);
            }
            catch (IOException exception)
            {
                result.Errors.Add("Could not remove " + entry.Path + ": " + exception.Message);
                return;
            }
            catch (UnauthorizedAccessException exception)
            {
                result.Errors.Add("Could not remove " + entry.Path + ": " + exception.Message);
                return;
            }
            catch (System.Security.SecurityException exception)
            {
                result.Errors.Add("Could not remove " + entry.Path + ": " + exception.Message);
                return;
            }

            result.RemovedRegistry++;
        }

        public static List<string> FilterRemovable(IEnumerable<string> files)
        {
            var roots = Safety.RemovalRoots();
            return (files ?? Enumerable.Empty<string>())
                .Where(file => Safety.IsSafeRemovalPath(file, roots))
                .ToList();
        }
    }
}
