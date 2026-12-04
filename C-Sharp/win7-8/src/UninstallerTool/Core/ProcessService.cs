using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using UninstallerTool.Infrastructure;
using UninstallerTool.Models;

namespace UninstallerTool.Core
{
    internal static class ProcessService
    {
        private sealed class ProcessNode
        {
            public int Pid;
            public int ParentPid;
        }

        public static List<ProcessEntry> ScanProcesses()
        {
            var entries = new List<ProcessEntry>();
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        var executable = QueryExecutablePath(process.Id);
                        if (executable.Length == 0)
                        {
                            try
                            {
                                executable = process.MainModule == null ? string.Empty : process.MainModule.FileName;
                            }
                            catch (System.ComponentModel.Win32Exception)
                            {
                            }
                            catch (InvalidOperationException)
                            {
                            }
                            catch (NotSupportedException)
                            {
                            }
                        }

                        var name = executable.Length > 0 ? Path.GetFileName(executable) : process.ProcessName;
                        long creationTime = 0;
                        try
                        {
                            creationTime = process.StartTime.ToUniversalTime().Ticks;
                        }
                        catch (System.ComponentModel.Win32Exception)
                        {
                        }
                        catch (InvalidOperationException)
                        {
                        }
                        catch (NotSupportedException)
                        {
                        }

                        entries.Add(new ProcessEntry(
                            process.Id,
                            name,
                            Safety.NormalizePath(executable),
                            creationTime));
                    }
                    catch (System.ComponentModel.Win32Exception)
                    {
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    catch (System.Security.SecurityException)
                    {
                    }
                }
            }

            return entries;
        }

        public static bool ContainsCurrentProcess(ProgramEntry program)
        {
            var roots = ProgramPaths(program);
            if (roots.Count == 0)
            {
                return false;
            }

            try
            {
                using (var current = Process.GetCurrentProcess())
                {
                    var executable = current.MainModule == null ? string.Empty : current.MainModule.FileName;
                    if (executable.Length == 0)
                    {
                        return false;
                    }

                    return roots.Any(root => Safety.IsWithin(executable, root));
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (System.Security.SecurityException)
            {
                return false;
            }
        }

        public static HashSet<string> ProgramPaths(ProgramEntry program)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (program == null)
            {
                return paths;
            }

            if (Safety.IsSafeProgramDirectory(program.InstallLocation))
            {
                paths.Add(Safety.NormalizePath(program.InstallLocation));
            }

            var icon = Formatting.SplitIconReference(program.Icon);
            if (Formatting.IsFile(icon.Path))
            {
                var directory = Path.GetDirectoryName(icon.Path) ?? string.Empty;
                if (Safety.IsSafeProgramDirectory(directory))
                {
                    paths.Add(Safety.NormalizePath(directory));
                }
            }

            foreach (var command in new[] { program.UninstallString, program.QuietUninstallString })
            {
                var parts = UninstallCommands.SplitWindowsCommand(command);
                if (parts.Count == 0 || !Formatting.IsFile(parts[0]))
                {
                    continue;
                }

                var directory = Path.GetDirectoryName(parts[0]) ?? string.Empty;
                if (Safety.IsSafeProgramDirectory(directory))
                {
                    paths.Add(Safety.NormalizePath(directory));
                }
            }

            paths.Remove(string.Empty);
            return paths;
        }

        public static List<ProcessEntry> FindRunning(ProgramEntry program, IReadOnlyList<ProcessEntry> snapshot = null)
        {
            var roots = ProgramPaths(program).OrderBy(item => item, StringComparer.OrdinalIgnoreCase).ToList();
            if (roots.Count == 0)
            {
                return new List<ProcessEntry>();
            }

            var entries = snapshot ?? ScanProcesses();
            var matches = new List<ProcessEntry>();
            foreach (var entry in entries)
            {
                if (entry.Executable.Length == 0 || entry.Pid == CurrentProcessId())
                {
                    continue;
                }

                foreach (var root in roots)
                {
                    if (Safety.IsWithin(entry.Executable, root))
                    {
                        matches.Add(entry);
                        break;
                    }
                }
            }

            return matches;
        }

        public static Dictionary<string, List<ProcessEntry>> BatchFindRunning(IEnumerable<ProgramEntry> programs)
        {
            var snapshot = ScanProcesses();
            var result = new Dictionary<string, List<ProcessEntry>>(StringComparer.Ordinal);
            foreach (var program in programs ?? Enumerable.Empty<ProgramEntry>())
            {
                result[program.Key] = FindRunning(program, snapshot);
            }

            return result;
        }

        public static (int Killed, List<string> Errors) KillProcesses(
            IEnumerable<ProcessEntry> entries,
            double timeoutSeconds = 5)
        {
            var closed = 0;
            var errors = new List<string>();
            var currentPid = CurrentProcessId();
            var timeout = TimeSpan.FromSeconds(Math.Max(0, timeoutSeconds));

            foreach (var entry in (entries ?? Enumerable.Empty<ProcessEntry>()).GroupBy(item => item.Pid).Select(group => group.First()))
            {
                if (entry.Pid <= 0 || entry.Pid == currentPid ||
                    string.Equals(Path.GetFileNameWithoutExtension(entry.Name), "msiexec", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    using (var process = Process.GetProcessById(entry.Pid))
                    {
                        if (!MatchesSnapshot(process, entry))
                        {
                            errors.Add("Skipped PID " + entry.Pid + " because the process identity changed");
                            continue;
                        }

                        if (process.HasExited)
                        {
                            continue;
                        }

                        var requestedClose = false;
                        try
                        {
                            requestedClose = process.CloseMainWindow();
                        }
                        catch (InvalidOperationException)
                        {
                        }
                        catch (System.ComponentModel.Win32Exception)
                        {
                        }

                        if (requestedClose && timeout > TimeSpan.Zero)
                        {
                            process.WaitForExit((int)Math.Min(timeout.TotalMilliseconds, 2000));
                        }

                        if (process.HasExited)
                        {
                            closed++;
                            continue;
                        }

                        if (!MatchesSnapshot(process, entry))
                        {
                            errors.Add("Skipped PID " + entry.Pid + " because its identity changed before termination");
                            continue;
                        }

                        process.Kill();
                        process.WaitForExit((int)Math.Min(timeout.TotalMilliseconds, 3000));
                        if (!process.HasExited)
                        {
                            errors.Add("PID " + entry.Pid + " did not exit after termination was requested");
                        }
                        else
                        {
                            closed++;
                        }
                    }
                }
                catch (ArgumentException)
                {
                }
                catch (InvalidOperationException)
                {
                }
                catch (System.ComponentModel.Win32Exception exception)
                {
                    errors.Add("PID " + entry.Pid + ": " + exception.Message);
                }
            }

            return (closed, errors);
        }

        public static List<int> DescendantPids(int pid)
        {
            var nodes = QueryNodes();
            var children = new Dictionary<int, List<int>>();
            foreach (var node in nodes.Values)
            {
                if (!children.TryGetValue(node.ParentPid, out var list))
                {
                    list = new List<int>();
                    children[node.ParentPid] = list;
                }

                list.Add(node.Pid);
            }

            var result = new List<int> { pid };
            var queue = new Queue<int>();
            var seen = new HashSet<int> { pid };
            queue.Enqueue(pid);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (!children.TryGetValue(current, out var descendants))
                {
                    continue;
                }

                foreach (var child in descendants)
                {
                    if (seen.Add(child))
                    {
                        result.Add(child);
                        queue.Enqueue(child);
                    }
                }
            }

            return result;
        }

        public static int CountAliveProcesses(IEnumerable<int> processIds)
        {
            var count = 0;
            foreach (var pid in (processIds ?? Enumerable.Empty<int>()).Distinct())
            {
                try
                {
                    using (var process = Process.GetProcessById(pid))
                    {
                        if (!process.HasExited)
                        {
                            count++;
                        }
                    }
                }
                catch (ArgumentException)
                {
                }
                catch (InvalidOperationException)
                {
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }
            }

            return count;
        }

        public static double TreeMemoryMb(int pid)
        {
            long total = 0;
            foreach (var current in DescendantPids(pid))
            {
                try
                {
                    using (var process = Process.GetProcessById(current))
                    {
                        total += process.WorkingSet64;
                    }
                }
                catch (ArgumentException)
                {
                }
                catch (InvalidOperationException)
                {
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }
            }

            return total / (1024d * 1024d);
        }

        private static bool MatchesSnapshot(Process process, ProcessEntry entry)
        {
            if (process == null || entry == null || process.Id != entry.Pid)
            {
                return false;
            }

            if (entry.CreationTimeUtcTicks <= 0 || string.IsNullOrWhiteSpace(entry.Executable))
            {
                return false;
            }

            try
            {
                if (process.StartTime.ToUniversalTime().Ticks != entry.CreationTimeUtcTicks)
                {
                    return false;
                }

                var currentPath = QueryExecutablePath(process.Id);
                if (currentPath.Length == 0)
                {
                    try
                    {
                        currentPath = process.MainModule == null ? string.Empty : process.MainModule.FileName;
                    }
                    catch (System.ComponentModel.Win32Exception)
                    {
                        return false;
                    }
                }

                var current = Safety.NormalizePath(currentPath);
                return current.Length > 0 &&
                       string.Equals(current, entry.Executable, StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return false;
            }
            catch (NotSupportedException)
            {
                return false;
            }
            catch (System.Security.SecurityException)
            {
                return false;
            }
        }

        private static string QueryExecutablePath(int pid)
        {
            IntPtr handle = NativeMethods.OpenProcess(0x1000, false, pid);
            if (handle == IntPtr.Zero)
            {
                handle = NativeMethods.OpenProcess(0x0400, false, pid);
            }

            if (handle == IntPtr.Zero)
            {
                return string.Empty;
            }

            try
            {
                var buffer = new StringBuilder(32768);
                uint length = (uint)buffer.Capacity;
                try
                {
                    if (NativeMethods.QueryFullProcessImageName(handle, 0, buffer, ref length))
                    {
                        return buffer.ToString();
                    }
                }
                catch (EntryPointNotFoundException)
                {
                }

                return string.Empty;
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }
        }

        private static int CurrentProcessId()
        {
            using (var current = Process.GetCurrentProcess())
            {
                return current.Id;
            }
        }

        private static Dictionary<int, ProcessNode> QueryNodes()
        {
            var nodes = new Dictionary<int, ProcessNode>();
            try
            {
                foreach (var entry in NativeMethods.EnumerateProcesses())
                {
                    var pid = (int)entry.ProcessId;
                    nodes[pid] = new ProcessNode
                    {
                        Pid = pid,
                        ParentPid = (int)entry.ParentProcessId
                    };
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return nodes;
        }
    }
}
