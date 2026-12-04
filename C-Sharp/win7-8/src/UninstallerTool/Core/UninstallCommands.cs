using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UninstallerTool.Models;

namespace UninstallerTool.Core
{
    internal enum InstallerType
    {
        Unknown,
        Msi,
        InnoSetup,
        Nsis,
        InstallShield,
        Burn,
        Squirrel,
        ClickOnce
    }

    internal static class UninstallCommands
    {
        private static readonly HashSet<int> MsiSuccessCodes = new HashSet<int> { 0, 1605, 1614, 1641, 3010 };
        private static readonly HashSet<int> MsiRebootCodes = new HashSet<int> { 1641, 3010 };
        private static readonly Regex GuidOnly = new Regex(@"^\{[0-9A-Fa-f-]{36}\}$", RegexOptions.Compiled);
        private static readonly Regex ExecutableEnding = new Regex(@"(?<exe>.+?\.(?:exe|com|bat|cmd))(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MsiInstallSwitch = new Regex(@"^/i(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex InnoUninstaller = new Regex(@"^unins\d*\.exe$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PackageIdentity = new Regex(@"^[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.Compiled);
        private static readonly HashSet<string> BatchExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".bat",
            ".cmd"
        };

        public static string SystemRoot()
        {
            var root = Environment.GetEnvironmentVariable("SYSTEMROOT") ??
                       Environment.GetEnvironmentVariable("WINDIR") ??
                       Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return string.IsNullOrWhiteSpace(root) ? @"C:\Windows" : root;
        }

        public static string System32Directory()
        {
            var directory = Environment.GetFolderPath(Environment.SpecialFolder.System);
            return string.IsNullOrWhiteSpace(directory) ? Path.Combine(SystemRoot(), "System32") : directory;
        }

        public static string PowerShellPath()
        {
            var candidate = Path.Combine(System32Directory(), "WindowsPowerShell", "v1.0", "powershell.exe");
            return File.Exists(candidate) ? candidate : string.Empty;
        }

        public static string CmdPath()
        {
            var candidate = Path.Combine(System32Directory(), "cmd.exe");
            return File.Exists(candidate) ? candidate : string.Empty;
        }

        public static string MsiexecPath()
        {
            var candidate = Path.Combine(System32Directory(), "msiexec.exe");
            return File.Exists(candidate) ? candidate : string.Empty;
        }

        public static string Rundll32Path()
        {
            var candidate = Path.Combine(System32Directory(), "rundll32.exe");
            return File.Exists(candidate) ? candidate : string.Empty;
        }

        public static List<string> SplitWindowsCommand(string command)
        {
            var text = Environment.ExpandEnvironmentVariables(command ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                return new List<string>();
            }

            if (GuidOnly.IsMatch(text))
            {
                var msi = MsiexecPath();
                return new List<string> { msi.Length == 0 ? "msiexec.exe" : msi, "/x", text };
            }

            string executable;
            string remainder;
            if (text[0] == '"')
            {
                var end = FindClosingQuote(text, 1);
                if (end < 0)
                {
                    return new List<string>();
                }

                executable = text.Substring(1, end - 1);
                remainder = text.Substring(end + 1).Trim();
            }
            else
            {
                var match = ExecutableEnding.Match(text);
                if (match.Success)
                {
                    executable = match.Groups["exe"].Value;
                    remainder = text.Substring(match.Index + match.Length).Trim();
                }
                else
                {
                    var separator = text.IndexOfAny(new[] { ' ', '\t' });
                    if (separator < 0)
                    {
                        executable = text;
                        remainder = string.Empty;
                    }
                    else
                    {
                        executable = text.Substring(0, separator);
                        remainder = text.Substring(separator + 1).Trim();
                    }
                }
            }

            var result = new List<string> { executable };
            result.AddRange(SplitArguments(remainder));
            return result;
        }

        public static List<string> SplitArguments(string arguments)
        {
            var tokens = new List<string>();
            if (string.IsNullOrEmpty(arguments))
            {
                return tokens;
            }

            var current = new StringBuilder();
            var quoted = false;
            var index = 0;

            while (index < arguments.Length)
            {
                var slashCount = 0;
                while (index < arguments.Length && arguments[index] == '\\')
                {
                    slashCount++;
                    index++;
                }

                if (index < arguments.Length && arguments[index] == '"')
                {
                    current.Append('\\', slashCount / 2);
                    if (slashCount % 2 == 0)
                    {
                        if (quoted && index + 1 < arguments.Length && arguments[index + 1] == '"')
                        {
                            current.Append('"');
                            index++;
                        }
                        else
                        {
                            quoted = !quoted;
                        }
                    }
                    else
                    {
                        current.Append('"');
                    }

                    index++;
                    continue;
                }

                current.Append('\\', slashCount);
                if (index >= arguments.Length)
                {
                    break;
                }

                var character = arguments[index];
                if (char.IsWhiteSpace(character) && !quoted)
                {
                    if (current.Length > 0)
                    {
                        tokens.Add(current.ToString());
                        current.Clear();
                    }

                    index++;
                    while (index < arguments.Length && char.IsWhiteSpace(arguments[index]))
                    {
                        index++;
                    }

                    continue;
                }

                current.Append(character);
                index++;
            }

            if (current.Length > 0 || quoted)
            {
                tokens.Add(current.ToString());
            }

            return tokens;
        }

        public static bool IsMsiCommand(IReadOnlyList<string> arguments)
        {
            if (arguments == null || arguments.Count == 0)
            {
                return false;
            }

            var name = Path.GetFileName(arguments[0]);
            return string.Equals(name, "msiexec", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "msiexec.exe", StringComparison.OrdinalIgnoreCase);
        }

        public static InstallerType DetectInstallerType(ProgramEntry program)
        {
            if (program == null)
            {
                return InstallerType.Unknown;
            }

            var commands = new[] { program.QuietUninstallString, program.UninstallString }
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(SplitWindowsCommand)
                .Where(item => item.Count > 0)
                .ToList();

            if (commands.Any(IsMsiCommand))
            {
                return InstallerType.Msi;
            }

            foreach (var command in commands)
            {
                var executable = command[0];
                var fileName = Path.GetFileName(executable);
                var tail = string.Join(" ", command.Skip(1));
                var combined = executable + " " + tail;

                if (combined.IndexOf("dfshim.dll", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    combined.IndexOf("ShArpMaintain", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return InstallerType.ClickOnce;
                }

                if (string.Equals(fileName, "Update.exe", StringComparison.OrdinalIgnoreCase) &&
                    tail.IndexOf("--uninstall", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return InstallerType.Squirrel;
                }

                if (program.RegistrySubkey.IndexOf("_is1", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    InnoUninstaller.IsMatch(fileName))
                {
                    return InstallerType.InnoSetup;
                }

                var signature = ReadExecutableSignature(executable);
                if (signature.IndexOf("NullsoftInst", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    signature.IndexOf("Nullsoft Install System", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return InstallerType.Nsis;
                }

                if (signature.IndexOf("WixBundle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    signature.IndexOf("WixStdBA", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return InstallerType.Burn;
                }

                if (signature.IndexOf("InstallShield", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    tail.IndexOf("-removeonly", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    tail.IndexOf("/f1", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return InstallerType.InstallShield;
                }

                if (fileName.StartsWith("bundle", StringComparison.OrdinalIgnoreCase) &&
                    tail.IndexOf("/uninstall", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return InstallerType.Burn;
                }
            }

            return InstallerType.Unknown;
        }

        public static List<string> BuildUninstallCommand(ProgramEntry program, bool silent)
        {
            if (program == null)
            {
                return new List<string>();
            }

            var source = silent && !string.IsNullOrWhiteSpace(program.QuietUninstallString)
                ? program.QuietUninstallString
                : program.UninstallString;
            if (string.IsNullOrWhiteSpace(source))
            {
                source = program.QuietUninstallString;
            }

            var arguments = SplitWindowsCommand(source);
            if (arguments.Count == 0)
            {
                return arguments;
            }

            if (IsMsiCommand(arguments))
            {
                return BuildMsiCommand(arguments, silent);
            }

            if (!silent || !string.IsNullOrWhiteSpace(program.QuietUninstallString))
            {
                return arguments;
            }

            return ApplySilentArguments(program, arguments, DetectInstallerType(program));
        }

        public static List<string> BuildUninstallCommand(string uninstallString, bool silent)
        {
            var arguments = SplitWindowsCommand(uninstallString);
            if (arguments.Count == 0 || !silent)
            {
                return arguments;
            }

            if (IsMsiCommand(arguments))
            {
                return BuildMsiCommand(arguments, true);
            }

            return new List<string>();
        }

        private static List<string> ApplySilentArguments(ProgramEntry program, List<string> arguments, InstallerType type)
        {
            switch (type)
            {
                case InstallerType.InnoSetup:
                    AddUnique(arguments, "/VERYSILENT");
                    AddUnique(arguments, "/SUPPRESSMSGBOXES");
                    AddUnique(arguments, "/NORESTART");
                    break;
                case InstallerType.Nsis:
                    AddUnique(arguments, "/S");
                    break;
                case InstallerType.Burn:
                    AddUnique(arguments, "/uninstall");
                    AddUnique(arguments, "/quiet");
                    AddUnique(arguments, "/norestart");
                    break;
                case InstallerType.Squirrel:
                    AddUnique(arguments, "--uninstall");
                    AddUnique(arguments, "-s");
                    break;
                case InstallerType.InstallShield:
                    var responseFile = FindInstallShieldResponseFile(arguments[0]);
                    if (responseFile.Length > 0)
                    {
                        AddUnique(arguments, "/s");
                        AddUnique(arguments, "/f1" + responseFile);
                        break;
                    }

                    var originalTail = string.Join(" ", arguments.Skip(1));
                    if (originalTail.IndexOf("/v", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        originalTail.IndexOf("/x", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        AddUnique(arguments, "/s");
                        AddUnique(arguments, "/v/qn");
                        break;
                    }

                    return new List<string>();
                default:
                    return new List<string>();
            }

            return arguments;
        }

        private static string FindInstallShieldResponseFile(string executable)
        {
            var directory = Path.GetDirectoryName(executable) ?? string.Empty;
            foreach (var name in new[] { "uninstall.iss", "setup.iss", "response.iss" })
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return string.Empty;
        }

        private static void AddUnique(List<string> arguments, string value)
        {
            if (!arguments.Any(item => string.Equals(item, value, StringComparison.OrdinalIgnoreCase)))
            {
                arguments.Add(value);
            }
        }

        private static string ReadExecutableSignature(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return string.Empty;
                }

                var info = FileVersionInfo.GetVersionInfo(path);
                var metadata = string.Join(" ", info.CompanyName, info.FileDescription, info.ProductName);
                if (metadata.IndexOf("Nullsoft", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    metadata.IndexOf("NSIS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    metadata.IndexOf("InstallShield", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    metadata.IndexOf("Wix", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return metadata;
                }

                using (var stream = File.OpenRead(path))
                {
                    const int signatureWindow = 1024 * 1024;
                    var length = (int)Math.Min(stream.Length, signatureWindow);
                    var bytes = new byte[length];
                    var read = stream.Read(bytes, 0, bytes.Length);
                    var beginning = Encoding.ASCII.GetString(bytes, 0, read) + " " + Encoding.Unicode.GetString(bytes, 0, read);
                    if (stream.Length > signatureWindow)
                    {
                        stream.Position = Math.Max(0, stream.Length - signatureWindow);
                        var tail = new byte[signatureWindow];
                        read = stream.Read(tail, 0, tail.Length);
                        beginning += " " + Encoding.ASCII.GetString(tail, 0, read) + " " + Encoding.Unicode.GetString(tail, 0, read);
                    }

                    return metadata + " " + beginning;
                }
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
            catch (ArgumentException)
            {
                return string.Empty;
            }
            catch (BadImageFormatException)
            {
                return string.Empty;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return string.Empty;
            }
        }

        public static bool IsFullyQualifiedPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
            {
                return false;
            }

            var root = Path.GetPathRoot(path) ?? string.Empty;
            if (root.Length == 3 && char.IsLetter(root[0]) && root[1] == ':' &&
                (root[2] == Path.DirectorySeparatorChar || root[2] == Path.AltDirectorySeparatorChar))
            {
                return true;
            }

            if (!path.StartsWith("\\\\", StringComparison.Ordinal) ||
                path.StartsWith("\\\\?\\", StringComparison.Ordinal) ||
                path.StartsWith("\\\\.\\", StringComparison.Ordinal))
            {
                return false;
            }

            return root.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).Length >= 2;
        }

        public static string ResolveExecutable(string name)
        {
            var text = Environment.ExpandEnvironmentVariables((name ?? string.Empty).Trim()).Trim('"');
            if (text.Length == 0)
            {
                return string.Empty;
            }

            try
            {
                if (IsFullyQualifiedPath(text))
                {
                    var fullPath = Path.GetFullPath(text);
                    return File.Exists(fullPath) && !Safety.HasReparseComponent(fullPath) ? fullPath : string.Empty;
                }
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

            if (text.IndexOf(':') >= 0 ||
                text.IndexOf(Path.DirectorySeparatorChar) >= 0 ||
                text.IndexOf(Path.AltDirectorySeparatorChar) >= 0)
            {
                return string.Empty;
            }

            var systemName = Path.GetFileName(text);
            string candidate;
            switch (systemName.ToLowerInvariant())
            {
                case "powershell":
                case "powershell.exe":
                    candidate = PowerShellPath();
                    break;
                case "cmd":
                case "cmd.exe":
                    candidate = CmdPath();
                    break;
                case "msiexec":
                case "msiexec.exe":
                    candidate = MsiexecPath();
                    break;
                case "rundll32":
                case "rundll32.exe":
                    candidate = Rundll32Path();
                    break;
                default:
                    return string.Empty;
            }

            if (candidate.Length == 0 || !File.Exists(candidate))
            {
                return string.Empty;
            }

            var resolved = Path.GetFullPath(candidate);
            return Safety.HasReparseComponent(resolved) ? string.Empty : resolved;
        }

        public static bool CommandExists(IReadOnlyList<string> arguments)
        {
            return arguments != null && arguments.Count > 0 && ResolveExecutable(arguments[0]).Length > 0;
        }

        public static List<string> PrepareProcessArguments(IReadOnlyList<string> arguments)
        {
            if (arguments == null || arguments.Count == 0)
            {
                throw new ArgumentException("Empty command", nameof(arguments));
            }

            var executable = ResolveExecutable(arguments[0]);
            if (executable.Length == 0)
            {
                throw new FileNotFoundException("Executable not found at the specified trusted path", arguments[0]);
            }

            var prepared = new List<string> { executable };
            prepared.AddRange(arguments.Skip(1));

            if (BatchExtensions.Contains(Path.GetExtension(executable) ?? string.Empty))
            {
                var commandProcessor = CmdPath();
                if (commandProcessor.Length == 0)
                {
                    throw new FileNotFoundException("Windows command processor was not found");
                }

                return new List<string> { commandProcessor, "/d", "/s", "/c", QuoteCommandLine(prepared) };
            }

            return prepared;
        }

        public static bool ExitCodeSucceeded(IReadOnlyList<string> arguments, int code)
        {
            if (IsMsiCommand(arguments))
            {
                return MsiSuccessCodes.Contains(code);
            }

            return code == 0 || code == 1641 || code == 3010;
        }

        public static bool IsAlreadyUninstalled(IReadOnlyList<string> arguments, int code)
        {
            return IsMsiCommand(arguments) && (code == 1605 || code == 1614);
        }

        public static bool IsMsiBusy(IReadOnlyList<string> arguments, int code)
        {
            return IsMsiCommand(arguments) && code == 1618;
        }

        public static bool IsCancellationCode(IReadOnlyList<string> arguments, int code)
        {
            return IsMsiCommand(arguments) && (code == 1602 || code == 1223);
        }

        public static bool IsRebootCode(int code)
        {
            return MsiRebootCodes.Contains(code);
        }

        public static string ExitCodeDescription(IReadOnlyList<string> arguments, int code)
        {
            if (IsMsiBusy(arguments, code)) return "Windows Installer is busy with another operation";
            if (IsAlreadyUninstalled(arguments, code)) return "The product is already uninstalled";
            if (IsCancellationCode(arguments, code)) return "The uninstall operation was cancelled";
            if (code == 1603) return "Windows Installer reported a fatal installation error";
            if (IsRebootCode(code)) return "The operation completed and Windows must be restarted";
            return "The uninstaller exited with code " + code;
        }

        public static string QuoteCommandLine(IEnumerable<string> arguments)
        {
            return string.Join(" ", arguments.Select(QuoteArgument));
        }

        public static string QuoteArgument(string value)
        {
            var argument = value ?? string.Empty;
            if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0)
            {
                return argument;
            }

            var builder = new StringBuilder();
            builder.Append('"');
            var slashes = 0;
            foreach (var character in argument)
            {
                if (character == '\\')
                {
                    slashes++;
                    continue;
                }

                if (character == '"')
                {
                    builder.Append('\\', slashes * 2 + 1);
                    builder.Append('"');
                    slashes = 0;
                    continue;
                }

                builder.Append('\\', slashes);
                slashes = 0;
                builder.Append(character);
            }

            builder.Append('\\', slashes * 2);
            builder.Append('"');
            return builder.ToString();
        }

        private static List<string> BuildMsiCommand(List<string> arguments, bool silent)
        {
            var normalized = new List<string> { arguments[0] };
            var actionFound = false;
            for (var index = 1; index < arguments.Count; index++)
            {
                var argument = arguments[index];
                var installSwitch = MsiInstallSwitch.Match(argument);
                if (installSwitch.Success)
                {
                    normalized.Add("/x");
                    normalized.Add(installSwitch.Groups[1].Value);
                    actionFound = true;
                }
                else if (string.Equals(argument, "/i", StringComparison.OrdinalIgnoreCase))
                {
                    normalized.Add("/x");
                    actionFound = true;
                    if (index + 1 < arguments.Count)
                    {
                        normalized.Add(arguments[++index]);
                    }
                }
                else
                {
                    normalized.Add(argument);
                    var lowered = argument.ToLowerInvariant();
                    if (lowered == "/x" || lowered.StartsWith("/x{", StringComparison.Ordinal))
                    {
                        actionFound = true;
                    }
                }
            }

            if (!actionFound)
            {
                normalized.Insert(1, "/x");
            }

            if (silent)
            {
                if (!normalized.Any(item => string.Equals(item, "/quiet", StringComparison.OrdinalIgnoreCase) ||
                                            string.Equals(item, "/qn", StringComparison.OrdinalIgnoreCase) ||
                                            string.Equals(item, "/passive", StringComparison.OrdinalIgnoreCase)))
                {
                    normalized.Add("/quiet");
                }

                AddUnique(normalized, "/norestart");
            }

            return normalized;
        }

        private static int FindClosingQuote(string text, int start)
        {
            var slashes = 0;
            for (var index = start; index < text.Length; index++)
            {
                if (text[index] == '\\')
                {
                    slashes++;
                    continue;
                }

                if (text[index] == '"' && slashes % 2 == 0)
                {
                    return index;
                }

                slashes = 0;
            }

            return -1;
        }
    }
}
