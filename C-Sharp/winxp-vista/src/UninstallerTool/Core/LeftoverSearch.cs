using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UninstallerTool.Infrastructure;
using UninstallerTool.Models;

namespace UninstallerTool.Core
{
    internal static class LeftoverSearch
    {
        private static readonly Regex VersionSuffix = new Regex(
            @"^[\s._(-]+(?:v(?:ersion)?\s*)?\d+(?:[._-]\d+)*(?:\s*\([^)]*\))?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static Leftovers Search(
            ProgramEntry program,
            RegistrySnapshot snapshot,
            double budgetSeconds,
            Func<bool> cancelled,
            IEnumerable<ProgramEntry> protectedPrograms = null)
        {
            var result = new Leftovers
            {
                ProgramKey = program.Key,
                ProgramName = program.Name
            };

            var targetName = Formatting.NormalizeName(program.Name);
            var targetPublisher = Formatting.NormalizeName(program.Publisher);
            if (targetName.Length == 0)
            {
                return result;
            }

            var clock = Stopwatch.StartNew();
            var files = new List<string>();
            var otherPrograms = (protectedPrograms ?? Enumerable.Empty<ProgramEntry>())
                .Where(item => !string.Equals(item.Key, program.Key, StringComparison.Ordinal))
                .ToList();
            var protectedPaths = otherPrograms
                .SelectMany(ProcessService.ProgramPaths)
                .Where(item => item.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var installLocation = Safety.ExpandPath(program.InstallLocation);
            if (Directory.Exists(installLocation) &&
                Safety.IsSafeRemovalPath(installLocation, Safety.RemovalRoots()))
            {
                files.Add(Safety.AbsolutePath(installLocation));
            }

            bool ShouldStop()
            {
                return (cancelled != null && cancelled()) || clock.Elapsed.TotalSeconds >= budgetSeconds;
            }

            if (program.PackageFamily.Length > 0)
            {
                var packagesRoot = Safety.LocalAppDataDirectory;
                var packages = packagesRoot.Length == 0 ? string.Empty : Path.Combine(packagesRoot, "Packages");
                var candidate = Path.Combine(packages, program.PackageFamily);
                if (Directory.Exists(candidate) && Safety.IsSafeRemovalPath(candidate, Safety.RemovalRoots()))
                {
                    files.Add(Safety.AbsolutePath(candidate));
                }
            }

            foreach (var location in Safety.ProgramRoots().Concat(Safety.ExtraRoots()))
            {
                if (ShouldStop())
                {
                    result.TimedOut = true;
                    break;
                }

                if (CollectFromRoot(location, targetName, program.Name, targetPublisher, files, ShouldStop))
                {
                    result.TimedOut = true;
                    break;
                }
            }

            var unique = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in files)
            {
                var normalized = Safety.NormalizePath(path);
                if (normalized.Length == 0 || !seen.Add(normalized))
                {
                    continue;
                }

                if (!Directory.Exists(normalized) && !File.Exists(normalized))
                {
                    continue;
                }

                if (!Safety.IsSafeRemovalPath(normalized, Safety.RemovalRoots()))
                {
                    continue;
                }

                if (protectedPaths.Any(other => Safety.IsWithin(normalized, other) || Safety.IsWithin(other, normalized)))
                {
                    result.SearchErrors.Add("Skipped a path that overlaps another installed program: " + normalized);
                    continue;
                }

                unique.Add(Safety.AbsolutePath(path));
            }

            unique.Sort(StringComparer.OrdinalIgnoreCase);
            result.Files = unique;

            if (snapshot != null)
            {
                result.Registry = snapshot
                    .Find(program.Name, program.Publisher)
                    .Where(RegistrySnapshot.IsSafeEntry)
                    .Where(entry => !otherPrograms.Any(other =>
                        string.Equals(entry.Hive, other.RegistryHive, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(entry.Path, other.RegistrySubkey, StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            Log.Info(string.Format(
                "Leftovers for {0}: {1} paths, {2} registry keys",
                program.Name,
                result.Files.Count,
                result.Registry.Count));

            return result;
        }

        private static bool CollectFromRoot(
            string location,
            string targetName,
            string rawTargetName,
            string targetPublisher,
            List<string> found,
            Func<bool> shouldStop)
        {
            try
            {
                foreach (var directory in Directory.EnumerateDirectories(location))
                {
                    if (shouldStop())
                    {
                        return true;
                    }

                    if (Safety.IsReparsePoint(directory))
                    {
                        continue;
                    }

                    var rawEntryName = Path.GetFileName(directory);
                    var entryName = Formatting.NormalizeName(rawEntryName);
                    if (entryName == targetName)
                    {
                        found.Add(directory);
                        continue;
                    }

                    if (targetPublisher.Length > 0 && entryName == targetPublisher)
                    {
                        try
                        {
                            foreach (var child in Directory.EnumerateDirectories(directory))
                            {
                                if (shouldStop())
                                {
                                    return true;
                                }

                                if (!Safety.IsReparsePoint(child) &&
                                    Formatting.NormalizeName(Path.GetFileName(child)) == targetName)
                                {
                                    found.Add(child);
                                }
                            }
                        }
                        catch (IOException)
                        {
                        }
                        catch (UnauthorizedAccessException)
                        {
                        }

                        continue;
                    }

                    if (VersionedMatch(rawEntryName, rawTargetName))
                    {
                        found.Add(directory);
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return false;
        }

        private static bool VersionedMatch(string entryName, string targetName)
        {
            var candidate = (entryName ?? string.Empty).Trim();
            var target = (targetName ?? string.Empty).Trim();
            if (candidate.Length <= target.Length || target.Length < 3 ||
                !candidate.StartsWith(target, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return VersionSuffix.IsMatch(candidate.Substring(target.Length));
        }
    }
}
