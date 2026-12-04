using System.Collections.Generic;

namespace UninstallerTool.Models
{
    public sealed class Leftovers
    {
        public string ProgramKey { get; set; } = string.Empty;

        public string ProgramName { get; set; } = string.Empty;

        public List<string> Files { get; set; } = new List<string>();

        public List<RegistryEntry> Registry { get; set; } = new List<RegistryEntry>();

        public Dictionary<string, string> FileOwners { get; set; } = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> RegistryOwners { get; set; } = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);

        public List<string> ProgramNames { get; set; } = new List<string>();

        public List<UninstallResult> UninstallResults { get; set; } = new List<UninstallResult>();

        public List<string> SearchErrors { get; } = new List<string>();

        public bool TimedOut { get; set; }

        public bool HasItems => Files.Count > 0 || Registry.Count > 0;
    }

    public sealed class RemovalResult
    {
        public int RemovedFiles { get; set; }

        public int RemovedRegistry { get; set; }


        public List<string> Errors { get; } = new List<string>();

        public List<string> Backups { get; } = new List<string>();

        public List<LockingProcessInfo> LockingProcesses { get; } = new List<LockingProcessInfo>();
    }
}

namespace UninstallerTool.Models
{
    public sealed class LockingProcessInfo
    {
        public int ProcessId { get; set; }

        public string ApplicationName { get; set; } = string.Empty;

        public string ServiceName { get; set; } = string.Empty;
    }
}
