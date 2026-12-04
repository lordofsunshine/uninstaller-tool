using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace UninstallerTool.Infrastructure
{
    internal static class AppPaths
    {
        public const string AppId = "UninstallerTool";

        private static readonly string RootDirectory = BuildRootDirectory();

        public static string AppDataDirectory => RootDirectory;

        public static string CacheDirectory => EnsureDirectory(Path.Combine(RootDirectory, "cache"));

        public static string LogDirectory => EnsureDirectory(Path.Combine(RootDirectory, "logs"));

        public static string BackupDirectory => EnsureBackupDirectory();

        public static string SettingsFile => Path.Combine(RootDirectory, "settings.ini");

        public static string StoreCacheFile => Path.Combine(CacheDirectory, "store_apps.json");

        public static string SizeCacheFile => Path.Combine(CacheDirectory, "folder_sizes.json");

        public static string LogFile => Path.Combine(LogDirectory, "app.log");

        private static string BuildRootDirectory()
        {
            var testRoot = Environment.GetEnvironmentVariable("UNINSTALLERTOOL_TEST_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(testRoot) &&
                AppDomain.CurrentDomain.FriendlyName.IndexOf("UninstallerTool.Tests", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return EnsureDirectory(Path.GetFullPath(testRoot));
            }

            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local))
            {
                local = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "AppData",
                    "Local");
            }

            return EnsureDirectory(Path.Combine(local, AppId));
        }

        private static string EnsureBackupDirectory()
        {
            var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(common))
            {
                throw new IOException("The common application data directory is unavailable");
            }

            var applicationDirectory = Path.Combine(common, AppId);
            var backupDirectory = Path.Combine(applicationDirectory, "backups");
            EnsureProtectedDirectory(applicationDirectory);
            EnsureProtectedDirectory(backupDirectory);
            return backupDirectory;
        }

        private static void EnsureProtectedDirectory(string path)
        {
            var fullPath = Path.GetFullPath(path);
            var current = fullPath;
            var root = Path.GetPathRoot(fullPath) ?? string.Empty;
            while (current.Length > root.Length)
            {
                if (Directory.Exists(current))
                {
                    var attributes = File.GetAttributes(current);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new IOException("The registry backup directory contains a reparse point");
                    }
                }

                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                current = parent;
            }

            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            security.SetOwner(administrators);
            security.AddAccessRule(new FileSystemAccessRule(
                administrators,
                FileSystemRights.FullControl,
                inheritance,
                PropagationFlags.None,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                system,
                FileSystemRights.FullControl,
                inheritance,
                PropagationFlags.None,
                AccessControlType.Allow));

            if (!Directory.Exists(fullPath))
            {
                Directory.CreateDirectory(fullPath, security);
            }
            else
            {
                Directory.SetAccessControl(fullPath, security);
            }

            var actual = Directory.GetAccessControl(fullPath);
            if (!actual.AreAccessRulesProtected ||
                !administrators.Equals(actual.GetOwner(typeof(SecurityIdentifier))))
            {
                throw new UnauthorizedAccessException("The registry backup directory ownership or permissions could not be protected");
            }

            foreach (FileSystemAccessRule rule in actual.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                var sid = (SecurityIdentifier)rule.IdentityReference;
                if (rule.AccessControlType != AccessControlType.Allow ||
                    rule.FileSystemRights != FileSystemRights.FullControl ||
                    rule.InheritanceFlags != inheritance ||
                    (!sid.Equals(administrators) && !sid.Equals(system)))
                {
                    throw new UnauthorizedAccessException("The registry backup directory has an unexpected access rule");
                }
            }
        }

        private static string EnsureDirectory(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return path;
        }
    }
}
