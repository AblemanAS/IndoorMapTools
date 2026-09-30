using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace IndoorMapTools.Services.Infrastructure.Diagnostics
{
    internal static class ExceptionLogWriter
    {
        public static string TryWrite(Exception exception, string context, out string failure)
        {
            failure = null;
            try
            {
                string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
                Directory.CreateDirectory(directory);
                int processId;
                using(var process = Process.GetCurrentProcess()) processId = process.Id;
                string path = Path.Combine(directory, "error-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff") +
                    "-" + processId + "-" + Guid.NewGuid().ToString("N") + ".log");
                using(var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                using(var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    writer.WriteLine("UTC: " + DateTime.UtcNow.ToString("O"));
                    writer.WriteLine("Assembly: " + typeof(ExceptionLogWriter).Assembly.FullName);
                    writer.WriteLine("Context: " + context);
                    writer.WriteLine(exception?.ToString() ?? "No exception details available.");
                }
                return path;
            }
            catch(Exception error)
            {
                failure = error.GetType().Name;
                return null;
            }
        }
    }
}
