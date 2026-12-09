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

using IndoorMapTools.Services.Infrastructure.INI;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace IndoorMapTools.Services.Infrastructure.Configuration
{
    public sealed class ConfigurationService
    {
        private readonly string path;
        public ConfigurationService(string path = "config.json") =>
            this.path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, path));

        public bool Exists => File.Exists(path);

        public AppSettings Load()
        {
            if(File.Exists(path)) return Parse(File.ReadAllText(path, Encoding.UTF8));
            string legacyPath = Path.Combine(Path.GetDirectoryName(path), "config.ini");
            var settings = File.Exists(legacyPath) ? ReadLegacy(legacyPath) : new AppSettings();
            settings.Validate();
            return settings;
        }

        public static AppSettings Parse(string json)
        {
            AppSettings settings;
            try
            {
                var serializer = new JavaScriptSerializer();
                var values = serializer.DeserializeObject(json) as Dictionary<string, object>;
                if(values == null) throw new FormatException();
                // JavaScriptSerializer otherwise coerces strings, nulls and fractions into scalar settings.
                CheckType(values, "Version", typeof(int));
                CheckType(values, "CultureName", typeof(string), true);
                CheckType(values, "FgaTwoOptMaxPasses", typeof(int));
                CheckType(values, "AlternativeTileSourceEnabled", typeof(bool));
                CheckType(values, "SelectedTileSourceId", typeof(string), true);
                if(values.TryGetValue("TileSources", out object sources))
                {
                    if(!(sources is IList list)) throw new FormatException();
                    foreach(object item in list)
                    {
                        if(!(item is Dictionary<string, object> source)) throw new FormatException();
                        foreach(string key in new[] { "Id", "Name", "Url" }) CheckType(source, key, typeof(string));
                        foreach(string key in new[] { "ZoomOffset", "MinZoom", "MaxZoom" }) CheckType(source, key, typeof(int));
                        if(source.TryGetValue("Headers", out object headers))
                        {
                            if(!(headers is Dictionary<string, object> pairs)) throw new FormatException();
                            foreach(object value in pairs.Values)
                                if(!(value is string)) throw new FormatException();
                        }
                    }
                }
                settings = serializer.ConvertToType<AppSettings>(values);
            }
            catch(Exception ex) when(ex is ArgumentException || ex is InvalidOperationException ||
                ex is FormatException || ex is OverflowException)
            { throw new FormatException("Invalid configuration JSON."); }
            if(settings == null) throw new FormatException("Configuration must be an object.");
            settings.Validate();
            return settings;
        }

        private static void CheckType(Dictionary<string, object> values, string key, Type type, bool nullable = false)
        {
            if(values.TryGetValue(key, out object value) && !(nullable && value == null) &&
                (value == null || value.GetType() != type)) throw new FormatException();
        }

        public static AppSettings Copy(AppSettings settings)
        {
            if(settings == null) throw new ArgumentNullException(nameof(settings));
            settings.Validate();
            return Parse(new JavaScriptSerializer().Serialize(settings));
        }

        public void Save(AppSettings settings)
        {
            var snapshot = Copy(settings);
            string json = new JavaScriptSerializer().Serialize(snapshot);
            string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using(var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] data = new UTF8Encoding(false).GetBytes(json);
                    stream.Write(data, 0, data.Length);
                    stream.Flush(true);
                }
                // Never truncate the existing settings before the replacement is complete.
                if(File.Exists(path)) File.Replace(pending, path, null);
                else File.Move(pending, path);
            }
            finally
            {
                try { if(File.Exists(pending)) File.Delete(pending); }
                catch(IOException) { }
                catch(UnauthorizedAccessException) { }
            }
        }

        private static AppSettings ReadLegacy(string path)
        {
            var ini = new INIService(path);
            int ReadInt(string section, string key, int fallback)
            {
                string value = ini.ReadValue(section, key);
                if(value == null) return fallback;
                if(int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result)) return result;
                throw new FormatException("Invalid legacy integer setting: " + section + "/" + key);
            }
            var settings = new AppSettings();
            settings.FgaTwoOptMaxPasses = ReadInt("FGA", "two_opt_max_passes", settings.FgaTwoOptMaxPasses);
            string enabled = ini.ReadValue("OpenStreetMap", "alternative_tile_source_enabled");
            if(enabled != null)
            {
                if(!bool.TryParse(enabled, out bool value)) throw new FormatException("Invalid legacy tile source enable flag.");
                settings.AlternativeTileSourceEnabled = value;
            }
            string url = ini.ReadValue("OpenStreetMap", "tile_src_url");
            if(url == null && !settings.AlternativeTileSourceEnabled) return settings;
            var source = new TileSourceSettings
            {
                Id = "imported", Name = "Imported tile source", Url = url,
                ZoomOffset = ReadInt("OpenStreetMap", "tile_zoom_offset", 0),
                MinZoom = ReadInt("OpenStreetMap", "tile_min_zoom", 0),
                MaxZoom = ReadInt("OpenStreetMap", "tile_max_zoom", 19)
            };
            int count = ReadInt("OpenStreetMap", "tile_header_count", 0);
            if(count < 0) throw new FormatException("Invalid legacy header count.");
            for(int i = 0; i < count; i++)
            {
                string line = ini.ReadValue("OpenStreetMap", "tile_header_" + (i + 1).ToString(CultureInfo.InvariantCulture));
                int colon = line?.IndexOf(':') ?? -1;
                if(colon <= 0) throw new FormatException("Invalid legacy request header.");
                string name = line.Substring(0, colon).Trim();
                if(source.Headers.ContainsKey(name)) throw new FormatException("Duplicate legacy request header.");
                source.Headers.Add(name, line.Substring(colon + 1).Trim());
            }
            settings.TileSources.Add(source);
            settings.SelectedTileSourceId = source.Id;
            return settings;
        }
    }
}
