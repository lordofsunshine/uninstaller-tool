using System;
using System.Threading;

namespace UninstallerTool.Infrastructure
{
    internal sealed class ProgressCompat<T> : IProgress<T>
    {
        private readonly Action<T> _handler;
        private readonly SynchronizationContext _context;

        public ProgressCompat(Action<T> handler)
        {
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _context = SynchronizationContext.Current;
        }

        public void Report(T value)
        {
            if (_context == null || SynchronizationContext.Current == _context)
            {
                _handler(value);
                return;
            }

            _context.Post(state => _handler((T)state), value);
        }
    }
}
