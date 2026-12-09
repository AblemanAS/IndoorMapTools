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
using System.Globalization;
using System.Net.Http;

namespace IndoorMapTools.Services.Infrastructure.Configuration
{
    public sealed class AppSettings
    {
        public int Version { get; set; } = 1;
        // Null preserves the startup system-language selection.
        public string CultureName { get; set; }
        public int FgaTwoOptMaxPasses { get; set; } = Algorithm.FGASolver.TSPSolver.DefaultTwoOptMaxPasses;
        public bool AlternativeTileSourceEnabled { get; set; }
        public string SelectedTileSourceId { get; set; }
        public List<TileSourceSettings> TileSources { get; set; } = new List<TileSourceSettings>();

        public void Validate()
        {
            if(Version != 1) throw new FormatException("Unsupported configuration version.");
            if(CultureName != null)
            {
                if(string.IsNullOrWhiteSpace(CultureName)) throw new FormatException("CultureName must be a culture name or null.");
                try { CultureInfo.GetCultureInfo(CultureName); }
                catch(CultureNotFoundException) { throw new FormatException("Invalid CultureName."); }
            }
            if(FgaTwoOptMaxPasses < 0) throw new FormatException("FgaTwoOptMaxPasses must be nonnegative.");
            if(TileSources == null) throw new FormatException("TileSources must be an array.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach(var source in TileSources)
            {
                if(source == null || string.IsNullOrWhiteSpace(source.Id) || !ids.Add(source.Id))
                    throw new FormatException("Tile source IDs must be nonempty and unique.");
                source.Validate();
            }
            if((AlternativeTileSourceEnabled || !string.IsNullOrEmpty(SelectedTileSourceId)) &&
                !ids.Contains(SelectedTileSourceId ?? string.Empty))
                throw new FormatException("SelectedTileSourceId must identify an existing tile source.");
        }
    }

    public sealed class TileSourceSettings
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Url { get; set; }
        public int ZoomOffset { get; set; }
        public int MinZoom { get; set; }
        public int MaxZoom { get; set; } = 19;
        public Dictionary<string, string> Headers { get; set; } = new Dictionary<string, string>();

        internal void Validate()
        {
            if(string.IsNullOrWhiteSpace(Name)) throw new FormatException("A tile source name is required.");
            string probe = Url ?? string.Empty;
            foreach(string token in new[] { "{x}", "{y}", "{z}", "{lon}", "{lat}" })
                probe = probe.Replace(token, "0");
            if(probe.IndexOfAny(new[] { '{', '}', '\r', '\n', '\0' }) >= 0 ||
                !Uri.TryCreate(probe, UriKind.Absolute, out Uri uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new FormatException("A tile source requires an HTTP(S) URL with supported placeholders.");
            if(MinZoom < 0 || MaxZoom < MinZoom || (long)MaxZoom - ZoomOffset < 0 ||
                (long)MinZoom - ZoomOffset > 62)
                throw new FormatException("Invalid tile source zoom range or offset.");
            if(Headers == null) throw new FormatException("Headers must be an object.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var request = new HttpRequestMessage();
            foreach(var header in Headers)
            {
                if(string.IsNullOrWhiteSpace(header.Key) || !names.Add(header.Key) || header.Value == null ||
                    header.Key.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0 ||
                    header.Value.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                    throw new FormatException("Invalid or duplicate request header.");
                try { request.Headers.Add(header.Key, header.Value); }
                catch(Exception ex) when(ex is FormatException || ex is InvalidOperationException || ex is ArgumentException)
                { throw new FormatException("Invalid request header."); }
            }
        }
    }
}
