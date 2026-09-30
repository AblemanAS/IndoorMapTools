using IndoorMapTools.Services.Infrastructure.Diagnostics;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace IndoorMapTools.Services.Presentation
{
    internal sealed class UnhandledExceptionHandler
    {
        private int reportingFatal;

        public UnhandledExceptionHandler(System.Windows.Application application)
        {
            application.DispatcherUnhandledException += OnDispatcherException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        }

        private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            // Handling here means reporting and terminating, never resuming the UI operation.
            e.Handled = true;
            ReportFatal(e.Exception, "UI / startup");
        }

        private void OnDomainException(object sender, UnhandledExceptionEventArgs e)
            => ReportFatal(e.ExceptionObject as Exception, "Unhandled thread exception");

        private void OnUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            e.SetObserved();
            ReportFatal(e.Exception, "Unobserved asynchronous operation");
        }

        private void ReportFatal(Exception exception, string context)
        {
            if(Interlocked.Exchange(ref reportingFatal, 1) != 0) return;
            try
            {
                string path = ExceptionLogWriter.TryWrite(exception, context, out string failure);
                string message = "IndoorMapTools must close because of an unexpected error.\n" +
                    "Unsaved changes will be lost.\n\n" + Describe(exception, context) + "\n\n" +
                    DescribeLog(path, failure);
                // Do not wait for the WPF dispatcher or traverse windows on a failing thread.
                MessageBoxW(IntPtr.Zero, message, "IndoorMapTools - Fatal error", 0x10 | 0x10000 | 0x40000);
            }
            catch
            {
                try { MessageBoxW(IntPtr.Zero, "IndoorMapTools encountered a fatal error and must close. Error reporting failed.",
                    "IndoorMapTools - Fatal error", 0x10 | 0x10000 | 0x40000); }
                catch { }
            }
            finally
            {
                // Avoid Closing handlers, save prompts, and other application work in a corrupt state.
                Environment.Exit(1);
            }
        }

        internal static string Describe(Exception exception, string context)
        {
            string details = exception?.ToString() ?? "No exception details available.";
            const int limit = 5000;
            if(details.Length > limit) details = details.Substring(0, limit) + "\n[Details truncated]";
            return (string.IsNullOrWhiteSpace(context) ? "" : context + "\n\n") + details;
        }

        internal static string DescribeLog(string path, string failure)
            => path != null ? "Error log: " + path : "The error log could not be saved beside the executable (" + failure + ").";

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
    }
}
