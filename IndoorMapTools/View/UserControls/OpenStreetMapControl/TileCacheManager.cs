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
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Media.Imaging;


namespace IndoorMapTools.OpenStreetMapControl
{
    public class TileCacheManager
    {
        private const string CACHE_PATH = "IndoorMapToolsTileCache";
        private const int EXPIRATION_PERIOD = 7;

        public static TileCacheManager instance;
        private static readonly object instanceLock = new();
        private static readonly object[] tileLocks = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();
        public static TileCacheManager Instance
        {
            get { lock(instanceLock) return instance ??= new TileCacheManager(); }
        }

        public TimeSpan ExpireAfter { get; set; } = TimeSpan.FromDays(EXPIRATION_PERIOD);
        private readonly string rootPath;

        public TileCacheManager()
        {
            rootPath = Path.Combine(Path.GetTempPath(), CACHE_PATH);
            CleanExpiredCache();
        }

        public static string CreateSourceId(string url, IReadOnlyDictionary<string, string> headers,
            int zoomOffset, int minZoom, int maxZoom)
        {
            using var data = new MemoryStream();
            using(var writer = new BinaryWriter(data, Encoding.UTF8, true))
            {
                // BinaryWriter prefixes strings with their UTF-8 byte lengths.
                writer.Write("tile-source-v1");
                writer.Write(url);
                writer.Write(zoomOffset);
                writer.Write(minZoom);
                writer.Write(maxZoom);
                writer.Write(headers?.Count ?? 0);
                if(headers != null)
                    foreach(var header in headers.OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        writer.Write(header.Key.ToLowerInvariant());
                        writer.Write(header.Value);
                    }
            }
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(data.ToArray())).Replace("-", "").ToLowerInvariant();
        }

        private string GetTilePath(string sourceId, long x, long y, int z) =>
            Path.Combine(rootPath, sourceId, z.ToString(), x.ToString(), $"{y}.png");

        private string GetMetaPath(string sourceId, long x, long y, int z) =>
            GetTilePath(sourceId, x, y, z) + ".meta";

        private static object GetTileLock(string path) =>
            tileLocks[(StringComparer.OrdinalIgnoreCase.GetHashCode(path) & int.MaxValue) % tileLocks.Length];

        private static string ImageHash(Stream stream)
        {
            using var sha = SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(stream));
        }

        private static TileMeta ReadMeta(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return new JavaScriptSerializer().Deserialize<TileMeta>(reader.ReadToEnd());
        }

        public bool TryLoadTile(string sourceId, long x, long y, int z, out BitmapImage image)
        {
            string tilePath = GetTilePath(sourceId, x, y, z);
            string metaPath = GetMetaPath(sourceId, x, y, z);
            image = null;

            if(!File.Exists(tilePath) || !File.Exists(metaPath))
                return false;

            try
            {
                var meta = ReadMeta(metaPath);
                if(DateTime.UtcNow - meta.DownloadedAt > ExpireAfter)
                    return false;

                // Replacement may occur in another process; this handle keeps one complete image.
                using var stream = new FileStream(tilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if(string.IsNullOrEmpty(meta.ImageHash) || ImageHash(stream) != meta.ImageHash)
                    return false;
                stream.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = stream;
                bmp.EndInit();
                bmp.Freeze();
                image = bmp;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public void SaveTile(string sourceId, long x, long y, int z, byte[] imageData)
        {
            string tilePath = GetTilePath(sourceId, x, y, z);
            string metaPath = GetMetaPath(sourceId, x, y, z);

            lock(GetTileLock(tilePath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(tilePath));
                string suffix = "." + Guid.NewGuid().ToString("N") + ".tmp";
                string pendingTile = tilePath + suffix, pendingMeta = metaPath + suffix;
                try
                {
                    File.WriteAllBytes(pendingTile, imageData);
                    using var data = new MemoryStream(imageData, false);
                    var meta = new TileMeta { DownloadedAt = DateTime.UtcNow, ImageHash = ImageHash(data) };
                    File.WriteAllText(pendingMeta, new JavaScriptSerializer().Serialize(meta));
                    // The pair is not atomic. Readers reject an intermediate or mixed pair by hash.
                    ReplaceCacheFile(pendingTile, tilePath);
                    ReplaceCacheFile(pendingMeta, metaPath);
                    SetTemporaryAttribute(tilePath);
                    SetTemporaryAttribute(metaPath);
                }
                finally
                {
                    TryDelete(pendingTile);
                    TryDelete(pendingMeta);
                }
            }
        }

        private static void ReplaceCacheFile(string source, string destination)
        {
            if(File.Exists(destination)) File.Replace(source, destination, null);
            else File.Move(source, destination);
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
        }

        public void CleanExpiredCache()
        {
            if(!Directory.Exists(rootPath))
                return;

            string[] metaFiles;
            try { metaFiles = Directory.GetFiles(rootPath, "*.meta", SearchOption.AllDirectories); }
            catch(IOException) { return; }
            catch(UnauthorizedAccessException) { return; }

            foreach(var metaFile in metaFiles)
            {
                string tilePath = metaFile.Substring(0, metaFile.Length - ".meta".Length);
                lock(GetTileLock(tilePath))
                {
                    try
                    {
                        var meta = ReadMeta(metaFile);
                        if(DateTime.UtcNow - meta.DownloadedAt > ExpireAfter)
                        {
                            File.Delete(metaFile);
                            File.Delete(tilePath);
                        }
                    }
                    catch(IOException) { }
                    catch(UnauthorizedAccessException) { }
                    catch
                    {
                        TryDelete(metaFile);
                    }
                }
            }
        }

        private class TileMeta
        {
            public DateTime DownloadedAt { get; set; }
            public string ImageHash { get; set; }
        }

        // ===== Windows Temporary Attribute 설정 =====
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetFileAttributes(string lpFileName, uint dwFileAttributes);

        private const uint FILE_ATTRIBUTE_TEMPORARY = 0x00000100;

        private void SetTemporaryAttribute(string filePath)
        { try { SetFileAttributes(filePath, FILE_ATTRIBUTE_TEMPORARY); } catch {} }
    }
}
