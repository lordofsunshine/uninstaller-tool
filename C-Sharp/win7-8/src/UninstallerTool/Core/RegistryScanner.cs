using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using UninstallerTool.Infrastructure;
using UninstallerTool.Models;

namespace UninstallerTool.Core
{
    internal static class RegistryScanner
    {
        internal sealed class UninstallBase
        {
            public UninstallBase(RegistryHive hive, RegistryView view, string hiveName, string path)
            {
                Hive = hive;
                View = view;
                HiveName = hiveName;
                Path = path;
            }

            public RegistryHive Hive { get; }

            public RegistryView View { get; }

            public string HiveName { get; }

            public string Path { get; }
        }

        public static readonly UninstallBase[] UninstallBases = BuildUninstallBases();

        private static UninstallBase[] BuildUninstallBases()
        {
            const string uninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            if (!Environment.Is64BitOperatingSystem)
            {
                return new[]
                {
                    new UninstallBase(RegistryHive.LocalMachine, RegistryView.Default, "HKEY_LOCAL_MACHINE", uninstallPath),
                    new UninstallBase(RegistryHive.CurrentUser, RegistryView.Default, "HKEY_CURRENT_USER", uninstallPath)
                };
            }

            return new[]
            {
                new UninstallBase(RegistryHive.LocalMachine, RegistryView.Registry64, "HKEY_LOCAL_MACHINE", uninstallPath),
                new UninstallBase(RegistryHive.LocalMachine, RegistryView.Registry32, "HKEY_LOCAL_MACHINE", uninstallPath),
                new UninstallBase(RegistryHive.CurrentUser, RegistryView.Registry64, "HKEY_CURRENT_USER", uninstallPath),
                new UninstallBase(RegistryHive.CurrentUser, RegistryView.Registry32, "HKEY_CURRENT_USER", uninstallPath)
            };
        }

        public static IReadOnlyList<ProgramEntry> ScanInstalledPrograms()
        {
            var programs = new Dictionary<string, ProgramEntry>(StringComparer.Ordinal);

            foreach (var root in UninstallBases)
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(root.Hive, root.View)
                               .OpenSubKey(root.Path))
                    {
                        if (baseKey == null)
                        {
                            continue;
                        }

                        foreach (var subKeyName in baseKey.GetSubKeyNames())
                        {
                            ProgramEntry program;
                            try
                            {
                                using (var subKey = baseKey.OpenSubKey(subKeyName))
                                {
                                    program = ReadProgram(subKey, root, subKeyName);
                                }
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

                            if (program == null)
                            {
                                continue;
                            }

                            var identity = string.Join(
                                "|",
                                program.Name.ToLowerInvariant(),
                                program.Version.ToLowerInvariant(),
                                program.UninstallString.ToLowerInvariant());

                            if (!programs.ContainsKey(identity))
                            {
                                programs[identity] = program;
                            }
                        }
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
                catch (System.Security.SecurityException)
                {
                }
                catch (ArgumentException)
                {
                }
            }

            return programs.Values
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }


        public static bool IsProgramRegistered(ProgramEntry program)
        {
            if (program == null || string.IsNullOrWhiteSpace(program.RegistrySubkey))
            {
                return false;
            }

            var hive = string.Equals(program.RegistryHive, "HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase)
                ? RegistryHive.CurrentUser
                : RegistryHive.LocalMachine;
            var view = RegistryView.Default;
            if (string.Equals(program.RegistryViewName, "Registry32", StringComparison.OrdinalIgnoreCase))
            {
                view = RegistryView.Registry32;
            }
            else if (string.Equals(program.RegistryViewName, "Registry64", StringComparison.OrdinalIgnoreCase))
            {
                view = RegistryView.Registry64;
            }

            try
            {
                using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (var key = baseKey.OpenSubKey(program.RegistrySubkey))
                {
                    return key != null;
                }
            }
            catch (IOException)
            {
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch (System.Security.SecurityException)
            {
                return true;
            }
        }

        private static ProgramEntry ReadProgram(RegistryKey key, UninstallBase root, string subKeyName)
        {
            if (key == null)
            {
                return null;
            }

            var name = ReadString(key, "DisplayName");
            var uninstall = ReadString(key, "UninstallString");
            var quiet = ReadString(key, "QuietUninstallString");
            var command = uninstall.Length > 0 ? uninstall : quiet;

            if (name.Length == 0 || command.Length == 0 || ReadSystemComponent(key) || ReadNoRemove(key) ||
                ReadString(key, "ParentKeyName").Length > 0 || ReadString(key, "ReleaseType").Length > 0)
            {
                return null;
            }

            var icon = ReadString(key, "DisplayIcon");
            var location = CleanLocation(ReadString(key, "InstallLocation"));
            if (location.Length == 0)
            {
                location = CleanLocation(IconDirectory(icon));
            }

            return new ProgramEntry
            {
                Name = name,
                UninstallString = Environment.ExpandEnvironmentVariables(uninstall),
                QuietUninstallString = Environment.ExpandEnvironmentVariables(quiet),
                InstallLocation = location,
                Publisher = ReadString(key, "Publisher"),
                InstallDate = ReadString(key, "InstallDate"),
                Version = ReadString(key, "DisplayVersion"),
                SizeKb = ReadSize(key),
                Icon = Environment.ExpandEnvironmentVariables(icon),
                Source = ProgramSource.Registry,
                RegistryHive = root.HiveName,
                RegistryViewName = root.View.ToString(),
                RegistrySubkey = root.Path + "\\" + subKeyName
            };
        }

        private static string ReadString(RegistryKey key, string name)
        {
            try
            {
                var value = key.GetValue(name);
                return value == null ? string.Empty : value.ToString().Trim();
            }
            catch (IOException)
            {
                return string.Empty;
            }
            catch (UnauthorizedAccessException)
            {
                return string.Empty;
            }
            catch (System.Security.SecurityException)
            {
                return string.Empty;
            }
        }

        private static long ReadSize(RegistryKey key)
        {
            try
            {
                var value = key.GetValue("EstimatedSize");
                if (value == null)
                {
                    return 0;
                }

                if (value is int number)
                {
                    return Math.Max(0, number);
                }

                return double.TryParse(
                    value.ToString(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var parsed)
                    ? (long)Math.Max(0, parsed)
                    : 0;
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

        private static bool ReadSystemComponent(RegistryKey key)
        {
            return ReadString(key, "SystemComponent") == "1";
        }

        private static bool ReadNoRemove(RegistryKey key)
        {
            try
            {
                var value = key.GetValue("NoRemove");
                return value != null && Convert.ToInt32(value, CultureInfo.InvariantCulture) != 0;
            }
            catch (Exception exception) when (exception is IOException ||
                                             exception is UnauthorizedAccessException ||
                                             exception is System.Security.SecurityException ||
                                             exception is FormatException ||
                                             exception is InvalidCastException)
            {
                return true;
            }
        }

        private static string IconDirectory(string displayIcon)
        {
            var reference = Formatting.SplitIconReference(displayIcon);
            return Formatting.IsFile(reference.Path) ? Path.GetDirectoryName(reference.Path) ?? string.Empty : string.Empty;
        }

        public static string CleanLocation(string value)
        {
            var text = Safety.ExpandPath(value);
            if (text.Length == 0)
            {
                return string.Empty;
            }

            var trimmed = Safety.AbsolutePath(text);
            if (trimmed.Length == 0)
            {
                return string.Empty;
            }

            return trimmed;
        }
    }
}
