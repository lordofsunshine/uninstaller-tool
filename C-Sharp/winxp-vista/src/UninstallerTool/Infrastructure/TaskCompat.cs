using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace UninstallerTool.Infrastructure
{
    internal static class TaskCompat
    {
        public static Task<TResult> Run<TResult>(Func<TResult> action)
        {
            return Run(action, CancellationToken.None);
        }

        public static Task<TResult> Run<TResult>(Func<TResult> action, CancellationToken cancellationToken)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            return Task.Factory.StartNew(action, cancellationToken, TaskCreationOptions.None, TaskScheduler.Default);
        }

        public static Task Run(Action action)
        {
            return Run(action, CancellationToken.None);
        }

        public static Task Run(Action action, CancellationToken cancellationToken)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            return Task.Factory.StartNew(action, cancellationToken, TaskCreationOptions.None, TaskScheduler.Default);
        }

        public static Task WhenAll(params Task[] tasks)
        {
            if (tasks == null)
            {
                throw new ArgumentNullException(nameof(tasks));
            }

            if (tasks.Length == 0)
            {
                var completed = new TaskCompletionSource<object>();
                completed.SetResult(null);
                return completed.Task;
            }

            var completion = new TaskCompletionSource<object>();
            Task.Factory.ContinueWhenAll(tasks, completed =>
            {
                var errors = completed
                    .Where(task => task.IsFaulted && task.Exception != null)
                    .SelectMany(task => task.Exception.InnerExceptions)
                    .ToArray();
                if (errors.Length > 0)
                {
                    completion.TrySetException(errors);
                }
                else if (completed.Any(task => task.IsCanceled))
                {
                    completion.TrySetCanceled();
                }
                else
                {
                    completion.TrySetResult(null);
                }
            });
            return completion.Task;
        }
    }
}
