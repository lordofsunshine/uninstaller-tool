namespace UninstallerTool.Models
{
    public sealed class ProcessEntry
    {
        public ProcessEntry(int pid, string name, string executable, long creationTimeUtcTicks = 0)
        {
            Pid = pid;
            Name = name ?? "?";
            Executable = executable ?? string.Empty;
            CreationTimeUtcTicks = creationTimeUtcTicks;
        }

        public int Pid { get; }

        public string Name { get; }

        public string Executable { get; }

        public long CreationTimeUtcTicks { get; }
    }
}
