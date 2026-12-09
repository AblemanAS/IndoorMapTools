/********************************************************************************
Copyright 2026-present Korea Advanced Institute of Science and Technology (KAIST)

Author: Kyuho Son

Licensed under the Apache License, Version 2.0 (the "License");
you may not use this file except in compliance with the License.
You may obtain a copy of the License at

    http://www.apache.org/licenses/LICENSE-2.0

Unless required by applicable law or agreed to in writing, software
distributed under the License is distributed on an "AS IS" BASIS,
WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
See the License for the specific language governing permissions and
limitations under the License.
********************************************************************************/

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace IndoorMapTools.Services.Infrastructure.INI
{
    public class INIService
    {
        private const int BUFFER_SIZE = 65535;

        private readonly string path;

        public INIService(string path) => this.path = Path.Combine(AppContext.BaseDirectory, path);

        public string ReadValue(string appName, string keyName)
        {
            if(!File.Exists(path)) File.WriteAllText(path, "");
            var builder = new StringBuilder(BUFFER_SIZE);
            if(GetPrivateProfileString(appName, keyName, "", builder, (uint)builder.Capacity, path) > 0)
                return builder.ToString();
            return null;
        }

        /// <summary>Writes the supplied keys without replacing the section. I/O failure may leave earlier keys written.</summary>
        public void WriteValues(string appName, IDictionary<string, string> values)
        {
            if(string.IsNullOrWhiteSpace(appName) || appName.IndexOfAny(new[] { '\0', '\r', '\n', '[', ']' }) >= 0)
                throw new ArgumentException("A valid INI section name is required.", nameof(appName));
            if(values == null) throw new ArgumentNullException(nameof(values));

            var entries = new List<KeyValuePair<string, string>>(values);
            // Validate the complete batch first; null has deletion semantics in the native API.
            foreach(var entry in entries)
            {
                if(string.IsNullOrWhiteSpace(entry.Key) || entry.Key.TrimStart().StartsWith(";") ||
                    entry.Key.IndexOfAny(new[] { '\0', '\r', '\n', '=', '[', ']' }) >= 0)
                    throw new ArgumentException("A valid INI key name is required.", nameof(values));
                if(entry.Value == null || entry.Value.IndexOfAny(new[] { '\0', '\r', '\n' }) >= 0)
                    throw new ArgumentException("INI values must be non-null, single-line strings.", nameof(values));
            }

            foreach(var entry in entries)
                if(!WritePrivateProfileString(appName, entry.Key, entry.Value, path))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to write INI settings.");
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WritePrivateProfileString(string lpAppName, string lpKeyName,
            string lpString, string lpFileName);

        [DllImport("kernel32.dll")]
        private static extern uint GetPrivateProfileString(string lpAppName, string lpKeyName,
            string lpDefault, StringBuilder lpReturnedString, uint nSize, string lpFileName);

    }
}
