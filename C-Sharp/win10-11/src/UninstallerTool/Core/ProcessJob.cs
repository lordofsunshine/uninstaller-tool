using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using UninstallerTool.Infrastructure;

namespace UninstallerTool.Core
{
    internal sealed class ProcessJob : IDisposable
    {
        private const uint CreateSuspended = 0x00000004;
        private const uint CreateUnicodeEnvironment = 0x00000400;
        private const uint CreateNoWindow = 0x08000000;
        private const uint StartfUseShowWindow = 0x00000001;
        private const ushort SwHide = 0;
        private const uint WaitObject0 = 0;
        private const uint StillActive = 259;
        private const int JobObjectBasicAccountingInformation = 1;

        private IntPtr _jobHandle;
        private IntPtr _processHandle;
        private Process _fallbackProcess;
        private bool _disposed;

        private ProcessJob(IntPtr jobHandle, IntPtr processHandle, int processId, Process fallbackProcess)
        {
            _jobHandle = jobHandle;
            _processHandle = processHandle;
            _fallbackProcess = fallbackProcess;
            ProcessId = processId;
        }

        public int ProcessId { get; }

        public bool UsesJobObject => _jobHandle != IntPtr.Zero;

        public bool RootHasExited
        {
            get
            {
                ThrowIfDisposed();
                if (_fallbackProcess != null)
                {
                    return _fallbackProcess.HasExited;
                }

                return NativeMethods.WaitForSingleObject(_processHandle, 0) == WaitObject0;
            }
        }

        public int RootExitCode
        {
            get
            {
                ThrowIfDisposed();
                if (_fallbackProcess != null)
                {
                    if (!_fallbackProcess.HasExited)
                    {
                        throw new InvalidOperationException("The uninstaller process is still running");
                    }

                    return _fallbackProcess.ExitCode;
                }

                uint code;
                if (!NativeMethods.GetExitCodeProcess(_processHandle, out code))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                if (code == StillActive)
                {
                    throw new InvalidOperationException("The uninstaller process is still running");
                }

                return unchecked((int)code);
            }
        }

        public uint ActiveProcessCount
        {
            get
            {
                ThrowIfDisposed();
                if (_fallbackProcess != null)
                {
                    if (_fallbackProcess.HasExited)
                    {
                        return (uint)ProcessService.DescendantPids(ProcessId)
                            .Skip(1)
                            .Count(IsProcessAlive);
                    }

                    return (uint)Math.Max(1, ProcessService.DescendantPids(ProcessId).Count(IsProcessAlive));
                }

                NativeMethods.JobObjectBasicAccountingInformation information;
                if (!NativeMethods.QueryInformationJobObject(
                    _jobHandle,
                    JobObjectBasicAccountingInformation,
                    out information,
                    (uint)Marshal.SizeOf(typeof(NativeMethods.JobObjectBasicAccountingInformation)),
                    IntPtr.Zero))
                {
                    var fallbackCount = ProcessService.CountAliveProcesses(ProcessService.DescendantPids(ProcessId));
                    return (uint)(RootHasExited ? fallbackCount : Math.Max(1, fallbackCount));
                }

                return information.ActiveProcesses;
            }
        }

        public double RootWorkingSetMb
        {
            get
            {
                try
                {
                    if (_fallbackProcess != null)
                    {
                        return _fallbackProcess.HasExited ? 0 : _fallbackProcess.WorkingSet64 / (1024d * 1024d);
                    }

                    using (var process = Process.GetProcessById(ProcessId))
                    {
                        return process.WorkingSet64 / (1024d * 1024d);
                    }
                }
                catch (ArgumentException)
                {
                    return 0;
                }
                catch (InvalidOperationException)
                {
                    return 0;
                }
                catch (Win32Exception)
                {
                    return 0;
                }
            }
        }

        public static ProcessJob Start(ProcessStartInfo startInfo)
        {
            if (startInfo == null || string.IsNullOrWhiteSpace(startInfo.FileName))
            {
                throw new ArgumentException("A process start configuration is required", nameof(startInfo));
            }

            var job = NativeMethods.CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero)
            {
                return StartFallback(startInfo, Marshal.GetLastWin32Error());
            }

            var startup = new NativeMethods.StartupInfo
            {
                Size = Marshal.SizeOf(typeof(NativeMethods.StartupInfo))
            };

            if (startInfo.CreateNoWindow)
            {
                startup.Flags = StartfUseShowWindow;
                startup.ShowWindow = SwHide;
            }

            var commandLine = new StringBuilder(
                UninstallCommands.QuoteArgument(startInfo.FileName) +
                (string.IsNullOrWhiteSpace(startInfo.Arguments) ? string.Empty : " " + startInfo.Arguments));
            NativeMethods.ProcessInformation processInformation;
            var flags = CreateSuspended | CreateUnicodeEnvironment;
            if (startInfo.CreateNoWindow)
            {
                flags |= CreateNoWindow;
            }

            var created = NativeMethods.CreateProcess(
                startInfo.FileName,
                commandLine,
                IntPtr.Zero,
                IntPtr.Zero,
                false,
                flags,
                IntPtr.Zero,
                string.IsNullOrWhiteSpace(startInfo.WorkingDirectory) ? null : startInfo.WorkingDirectory,
                ref startup,
                out processInformation);

            if (!created)
            {
                var error = Marshal.GetLastWin32Error();
                NativeMethods.CloseHandle(job);
                throw new Win32Exception(error);
            }

            if (!NativeMethods.AssignProcessToJobObject(job, processInformation.Process))
            {
                var error = Marshal.GetLastWin32Error();
                var terminated = TerminateSuspendedProcess(processInformation.Process);
                NativeMethods.CloseHandle(processInformation.Thread);
                NativeMethods.CloseHandle(processInformation.Process);
                NativeMethods.CloseHandle(job);
                if (!terminated)
                {
                    throw new Win32Exception(error, "The process could not be assigned to a Job Object or safely stopped.");
                }

                return StartFallback(startInfo, error);
            }

            if (NativeMethods.ResumeThread(processInformation.Thread) == uint.MaxValue)
            {
                var error = Marshal.GetLastWin32Error();
                var terminated = TerminateSuspendedProcess(processInformation.Process);
                NativeMethods.CloseHandle(processInformation.Thread);
                NativeMethods.CloseHandle(processInformation.Process);
                NativeMethods.CloseHandle(job);
                if (!terminated)
                {
                    throw new Win32Exception(error, "The uninstaller thread could not be resumed or safely stopped.");
                }

                throw new Win32Exception(error);
            }

            NativeMethods.CloseHandle(processInformation.Thread);
            return new ProcessJob(job, processInformation.Process, unchecked((int)processInformation.ProcessId), null);
        }

        public void RequestGracefulClose()
        {
            ThrowIfDisposed();
            foreach (var processId in ProcessService.DescendantPids(ProcessId))
            {
                try
                {
                    using (var process = Process.GetProcessById(processId))
                    {
                        if (process.HasExited ||
                            string.Equals(process.ProcessName, "msiexec", StringComparison.OrdinalIgnoreCase) ||
                            process.MainWindowHandle == IntPtr.Zero)
                        {
                            continue;
                        }

                        process.CloseMainWindow();
                    }
                }
                catch (ArgumentException)
                {
                }
                catch (InvalidOperationException)
                {
                }
                catch (Win32Exception)
                {
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_fallbackProcess != null)
            {
                _fallbackProcess.Dispose();
                _fallbackProcess = null;
            }

            if (_processHandle != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(_processHandle);
                _processHandle = IntPtr.Zero;
            }

            if (_jobHandle != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(_jobHandle);
                _jobHandle = IntPtr.Zero;
            }
        }

        private static bool TerminateSuspendedProcess(IntPtr processHandle)
        {
            NativeMethods.TerminateProcess(processHandle, 1);
            return NativeMethods.WaitForSingleObject(processHandle, 5000) == WaitObject0;
        }

        private static ProcessJob StartFallback(ProcessStartInfo startInfo, int reason)
        {
            Log.Warn("Job Object tracking is unavailable; using root-process monitoring. Win32 error: " + reason);
            var process = Process.Start(startInfo);
            if (process == null)
            {
                throw new InvalidOperationException("Could not start the uninstaller process");
            }

            return new ProcessJob(IntPtr.Zero, IntPtr.Zero, process.Id, process);
        }

        private static bool IsProcessAlive(int processId)
        {
            try
            {
                using (var process = Process.GetProcessById(processId))
                {
                    return !process.HasExited;
                }
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (Win32Exception)
            {
                return false;
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(ProcessJob));
            }
        }
    }
}
