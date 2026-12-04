using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UninstallerTool.Infrastructure;

namespace UninstallerTool.Core
{
    internal static class Safety
    {
        private static readonly Regex DriveOnly = new Regex(@"^[A-Za-z]:$", RegexOptions.Compiled);
        private static readonly Lazy<string[]> ProgramRootDirectories = new Lazy<string[]>(BuildProgramRoots);
        private static readonly Lazy<string[]> ExtraRootDirectories = new Lazy<string[]>(BuildExtraRoots);
        private static readonly Lazy<string[]> ProtectedSubtrees = new Lazy<string[]>(BuildProtectedDirectories);

        public static string ExpandPath(string value)
        {
            var text = (value ?? string.Empty).Trim().Trim('"').Trim();
            if (text.Length == 0)
            {
                return string.Empty;
            }

            text = Environment.ExpandEnvironmentVariables(text);
            if (DriveOnly.IsMatch(text))
            {
                text += Path.DirectorySeparatorChar;
            }

            return text;
        }

        public static string NormalizePath(string value)
        {
            var expanded = ExpandPath(value);
            if (expanded.Length == 0)
            {
                return string.Empty;
            }

            try
            {
                var full = Path.GetFullPath(expanded);
                var longPath = TryGetLongPath(full);
                return TrimTrailing(longPath ?? full).ToLowerInvariant();
            }
            catch (ArgumentException)
            {
                return string.Empty;
            }
            catch (NotSupportedException)
            {
                return string.Empty;
            }
            catch (PathTooLongException)
            {
                return string.Empty;
            }
        }

        public static string AbsolutePath(string value)
        {
            var text = ExpandPath(value);
            if (text.Length == 0)
            {
                return string.Empty;
            }

            try
            {
                return TrimTrailing(Path.GetFullPath(text));
            }
            catch (ArgumentException)
            {
                return string.Empty;
            }
            catch (NotSupportedException)
            {
                return string.Empty;
            }
            catch (PathTooLongException)
            {
                return string.Empty;
            }
        }

        public static int PathDepth(string path)
        {
            var normalized = NormalizePath(path);
            if (normalized.Length == 0)
            {
                return 0;
            }

            var root = Path.GetPathRoot(normalized) ?? string.Empty;
            return normalized.Substring(root.Length)
                .Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries)
                .Length;
        }

        public static bool IsWithin(string path, string root)
        {
            var child = NormalizePath(path);
            var parent = NormalizePath(root);
            if (child.Length == 0 || parent.Length == 0)
            {
                return false;
            }

            if (string.Equals(child, parent, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return child.StartsWith(EnsureTrailingSeparator(parent), StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsReparsePoint(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return true;
            }

            try
            {
                var attributes = File.GetAttributes(path);
                return (attributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint;
            }
            catch (FileNotFoundException)
            {
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }
            catch (IOException)
            {
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch (ArgumentException)
            {
                return true;
            }
            catch (NotSupportedException)
            {
                return true;
            }
            catch (System.Security.SecurityException)
            {
                return true;
            }
        }

        public static bool HasReparseComponent(string path)
        {
            var current = NormalizePath(path);
            if (current.Length == 0)
            {
                return true;
            }

            var root = Path.GetPathRoot(current) ?? string.Empty;
            while (current.Length > 0 && !string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
            {
                if (IsReparsePoint(current))
                {
                    return true;
                }

                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                current = parent;
            }

            return false;
        }

        public static string WindowsDirectory()
        {
            var root = Environment.GetEnvironmentVariable("SYSTEMROOT");
            if (string.IsNullOrWhiteSpace(root))
            {
                root = Environment.GetEnvironmentVariable("WINDIR");
            }

            if (string.IsNullOrWhiteSpace(root))
            {
                root = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            }

            return NormalizePath(string.IsNullOrWhiteSpace(root) ? @"C:\Windows" : root);
        }

        public static string[] ProgramRoots()
        {
            return ProgramRootDirectories.Value;
        }

        public static string[] ExtraRoots()
        {
            return ExtraRootDirectories.Value;
        }

        public static string LocalAppDataDirectory => GetLocalAppData();

        public static string[] ProtectedDirectories()
        {
            return ProtectedSubtrees.Value;
        }

        public static bool IsSafeProgramDirectory(string path)
        {
            var candidate = NormalizePath(path);
            if (candidate.Length == 0 || !SafeDirectoryExists(candidate))
            {
                return false;
            }

            if (IsVolumeRoot(candidate) || PathDepth(candidate) < 2 || HasReparseComponent(candidate))
            {
                return false;
            }

            if (IsWithin(candidate, WindowsDirectory()))
            {
                return false;
            }

            if (ProgramRoots().Any(root => string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            return !IsProtectedSubtree(candidate);
        }

        public static bool IsSafeRemovalPath(string path, IEnumerable<string> allowedRoots)
        {
            var candidate = NormalizePath(path);
            if (candidate.Length == 0 || IsVolumeRoot(candidate) || PathDepth(candidate) < 2)
            {
                return false;
            }

            var normalizedRoots = (allowedRoots ?? new string[0])
                .Select(NormalizePath)
                .Where(item => item.Length > 0)
                .ToArray();
            if (normalizedRoots.Any(root => string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            if (!normalizedRoots.Any(root => IsWithin(candidate, root)))
            {
                return false;
            }

            if (IsWithin(candidate, WindowsDirectory()) || IsProtectedSubtree(candidate))
            {
                return false;
            }

            if (IsReparsePoint(candidate))
            {
                return File.Exists(candidate) || Directory.Exists(candidate);
            }

            return !HasReparseComponent(candidate);
        }

        public static string[] RemovalRoots()
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in ProgramRoots().Concat(ExtraRoots()))
            {
                var normalized = NormalizePath(value);
                if (normalized.Length > 0 && seen.Add(normalized))
                {
                    result.Add(normalized);
                }
            }

            return result.ToArray();
        }

        private static bool IsProtectedSubtree(string candidate)
        {
            foreach (var protectedPath in ProtectedDirectories())
            {
                if (IsWithin(candidate, protectedPath))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsVolumeRoot(string path)
        {
            var root = Path.GetPathRoot(path) ?? string.Empty;
            return root.Length == 0 || string.Equals(TrimTrailing(path), TrimTrailing(root), StringComparison.OrdinalIgnoreCase);
        }

        private static string EnsureTrailingSeparator(string path)
        {
            return path.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? path
                : path + Path.DirectorySeparatorChar;
        }

        private static bool SafeDirectoryExists(string path)
        {
            try
            {
                return Directory.Exists(path);
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            catch (System.Security.SecurityException)
            {
                return false;
            }
        }

        private static string TrimTrailing(string path)
        {
            var root = Path.GetPathRoot(path) ?? string.Empty;
            var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return trimmed.Length < root.Length ? root : trimmed;
        }

        private static string TryGetLongPath(string path)
        {
            try
            {
                var builder = new StringBuilder(32768);
                var length = NativeMethods.GetLongPathName(path, builder, (uint)builder.Capacity);
                return length > 0 && length < builder.Capacity ? builder.ToString() : null;
            }
            catch (EntryPointNotFoundException)
            {
                return null;
            }
            catch (DllNotFoundException)
            {
                return null;
            }
        }

        private static string GetLocalAppData()
        {
            var value = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }

            value = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }

            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return string.IsNullOrWhiteSpace(profile) ? string.Empty : Path.Combine(profile, "Local Settings", "Application Data");
        }

        private static string GetRoamingAppData()
        {
            var value = Environment.GetEnvironmentVariable("APPDATA");
            return string.IsNullOrWhiteSpace(value)
                ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
                : value;
        }

        private static string GetCommonAppData()
        {
            var value = Environment.GetEnvironmentVariable("PROGRAMDATA");
            return string.IsNullOrWhiteSpace(value)
                ? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
                : value;
        }

        private static string GetProgramFiles()
        {
            var value = Environment.GetEnvironmentVariable("ProgramFiles");
            return string.IsNullOrWhiteSpace(value)
                ? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
                : value;
        }

        private static string[] BuildProgramRoots()
        {
            var programFiles = GetProgramFiles();
            var programFilesX86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            var local = GetLocalAppData();
            return NormalizeExisting(new[]
            {
                programFiles,
                programFilesX86,
                string.IsNullOrWhiteSpace(local) ? string.Empty : Path.Combine(local, "Programs")
            });
        }

        private static string[] BuildExtraRoots()
        {
            var appData = GetRoamingAppData();
            var local = GetLocalAppData();
            var programData = GetCommonAppData();
            var temp = Path.GetTempPath();
            return NormalizeExisting(new[]
            {
                temp,
                Environment.GetEnvironmentVariable("TEMP"),
                Environment.GetEnvironmentVariable("TMP"),
                appData,
                local,
                programData,
                string.IsNullOrWhiteSpace(programData) ? string.Empty : Path.Combine(programData, "Package Cache"),
                string.IsNullOrWhiteSpace(appData) ? string.Empty : Path.Combine(appData, @"Microsoft\Windows\Start Menu\Programs"),
                string.IsNullOrWhiteSpace(programData) ? string.Empty : Path.Combine(programData, @"Microsoft\Windows\Start Menu\Programs"),
                string.IsNullOrWhiteSpace(local) ? string.Empty : Path.Combine(local, "Packages"),
                string.IsNullOrWhiteSpace(local) ? string.Empty : Path.Combine(local, "Temp")
            });
        }

        private static string[] BuildProtectedDirectories()
        {
            var windows = WindowsDirectory();
            var programFiles = GetProgramFiles();
            var programFilesX86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            var programData = GetCommonAppData();
            var profile = Environment.GetEnvironmentVariable("USERPROFILE");
            if (string.IsNullOrWhiteSpace(profile))
            {
                profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }

            var candidates = new List<string>
            {
                windows,
                CombineIfAvailable(windows, "System32"),
                CombineIfAvailable(windows, "SysWOW64"),
                CombineIfAvailable(windows, "WinSxS"),
                CombineIfAvailable(windows, "servicing"),
                CombineIfAvailable(windows, "Installer"),
                CombineIfAvailable(programFiles, "Common Files"),
                CombineIfAvailable(programFiles, "WindowsApps"),
                CombineIfAvailable(programFiles, "Windows Defender"),
                CombineIfAvailable(programFiles, "Windows Defender Advanced Threat Protection"),
                CombineIfAvailable(programFilesX86, "Common Files"),
                CombineIfAvailable(programFilesX86, "WindowsApps"),
                CombineIfAvailable(programFilesX86, "Windows Defender"),
                CombineIfAvailable(programData, @"Microsoft\Windows Defender"),
                CombineIfAvailable(programData, @"Microsoft\Windows\Start Menu"),
                CombineIfAvailable(profile, "Desktop"),
                CombineIfAvailable(profile, "Documents"),
                CombineIfAvailable(profile, "Downloads")
            };

            return candidates
                .Select(NormalizePath)
                .Where(item => item.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static string CombineIfAvailable(string root, string relative)
        {
            return string.IsNullOrWhiteSpace(root) ? string.Empty : Path.Combine(root, relative);
        }

        private static string[] NormalizeExisting(IEnumerable<string> candidates)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in candidates)
            {
                var normalized = NormalizePath(candidate);
                if (normalized.Length == 0 || !seen.Add(normalized) || !SafeDirectoryExists(normalized))
                {
                    continue;
                }

                result.Add(normalized);
            }

            return result.ToArray();
        }
    }
}
