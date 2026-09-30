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

using IndoorMapTools.Algorithm;
using IndoorMapTools.Helper;
using IndoorMapTools.Model;
using IndoorMapTools.Services.Infrastructure.GeoLocation;
using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Bitmap = System.Drawing.Bitmap;

namespace IndoorMapTools.Services.Infrastructure.IMPJ
{
    public class IMPJExportService
    {
        private readonly GeoLocationService glSvc;

        public IMPJExportService(GeoLocationService glSvc) => this.glSvc = glSvc;

        public void Export(Project context, string filePath, Action<int> progressCb = null)
        {
            if(!(context.ReachableResolution > 0) || double.IsInfinity(context.ReachableResolution))
                throw new ArgumentException("Cell size must be finite and greater than zero.", nameof(context));
            var floorNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                IMPJDefinitions.META_ATTR_FILE_NAME, IMPJDefinitions.LANDMARKS_ATTR_FILE_NAME
            };
            char[] invalidNameChars = Path.GetInvalidFileNameChars();
            foreach(var floor in context.Building.Floors)
            {
                string name = floor.Name;
                if(string.IsNullOrWhiteSpace(name) || name.IndexOfAny(invalidNameChars) >= 0 ||
                    name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal))
                    throw new ArgumentException("Floor '" + name + "' is not a valid export directory name.", nameof(context));

                string deviceName = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
                bool numberedDevice = deviceName.Length == 4 &&
                    (deviceName.StartsWith("COM", StringComparison.Ordinal) || deviceName.StartsWith("LPT", StringComparison.Ordinal)) &&
                    "123456789\u00b9\u00b2\u00b3".IndexOf(deviceName[3]) >= 0;
                if(deviceName == "CON" || deviceName == "PRN" || deviceName == "AUX" || deviceName == "NUL" || numberedDevice)
                    throw new ArgumentException("Floor '" + name + "' uses a reserved Windows device name.", nameof(context));
                if(!floorNames.Add(name))
                    throw new ArgumentException("Floor '" + name + "' conflicts with another export entry.", nameof(context));

                if(!(floor.MapImagePPM > 0) || double.IsInfinity(floor.MapImagePPM))
                    throw new ArgumentException("Floor '" + floor.Name + "' must have a finite PPM greater than zero.", nameof(context));
                double scale = 1.0 / context.ReachableResolution / floor.MapImagePPM;
                if(!(scale > 0) || double.IsInfinity(scale))
                    throw new ArgumentException("Floor '" + floor.Name + "' has an unrepresentable OGM scale.", nameof(context));
            }

            string tempDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
            string destination = Path.GetFullPath(filePath);
            string archiveDirectory = Path.Combine(Path.GetDirectoryName(destination), ".imt-export-" + Guid.NewGuid().ToString("N"));
            string temporaryArchive = Path.Combine(archiveDirectory, "result.zip");
            bool ownsArchiveDirectory = false;

            int maximumProgress = checked(context.Building.Floors.Count * 20 + 4);
            var progBox = new CumulativeProgressBox(maximumProgress, p => progressCb?.Invoke(p));
            var transformerCache = new Dictionary<Floor, Matrix>();

            // 각 층별 Transform Matrix 캐시
            foreach(var floor in context.Building.Floors)
                floor.Reachable.Dispatcher.Invoke(() =>
                    transformerCache[floor] = CoordTransformAlgorithms.CalculateTransformer(floor.Reachable.PixelWidth,
                    floor.Reachable.PixelHeight, floor.MapImageRotation, 1 / floor.MapImagePPM));
            progBox.Report(1);

            try
            {
                Directory.CreateDirectory(tempDirectory);

                var buildingTask = Task.Run(() => // Building 데이터
                {
                    File.WriteAllText(Path.Combine(tempDirectory, IMPJDefinitions.META_ATTR_FILE_NAME), SerializeBuildingAttr(context.Building, context.CRS));
                    progBox.Report(1);
                });

                var landmarksTask = Task.Run(() => // Landmarks 데이터
                {
                    File.WriteAllText(Path.Combine(tempDirectory, IMPJDefinitions.LANDMARKS_ATTR_FILE_NAME),
                        SerializeLandmarkGroupsAttr(context.Building.LandmarkGroups, transformerCache));
                    progBox.Report(1);
                });

                var floorsTask = Task.Run(() => Parallel.ForEach(context.Building.Floors, floor => // Floor 데이터
                {
                    int completedStage = 0;
                    // Each floor reports synchronously; skipped stages count as completed work.
                    var progBoxfloor = new IntegerProgressBox(stage =>
                    {
                        int delta = stage - completedStage;
                        completedStage = stage;
                        progBox.Report(delta);
                    });

                    string currentFloorDirectory = Path.Combine(tempDirectory, floor.Name);
                    Directory.CreateDirectory(currentFloorDirectory);
                    var imageSize = PackMapImage(floor.MapImage, floor.MapImageRotation, Path.Combine(currentFloorDirectory, IMPJDefinitions.FLOOR_IMAGE_FILE_NAME));
                    progBoxfloor.Report(1);

                    progBoxfloor.Report(2);

                    using var ogm = ReachableAlgorithms.BuildOGMfromReachable(floor.Reachable, floor.MapImageRotation,
                        1.0 / context.ReachableResolution / floor.MapImagePPM, context.ConservativeCellValidation,
                        floor.Landmarks.Select(lm => lm.Outline), new IntegerProgressBox(p => progBoxfloor.Report(p * 16 / 100 + 2)));

                    ogm.Save(Path.Combine(currentFloorDirectory, IMPJDefinitions.FLOOR_OGM_FILE_NAME), ImageFormat.Png);
                    progBoxfloor.Report(19);
                    File.WriteAllText(Path.Combine(currentFloorDirectory, IMPJDefinitions.FLOOR_ATTR_FILE_NAME), SerializeFloorAttr(floor, context.ReachableResolution, context.CRS, imageSize));
                    progBoxfloor.Report(20);
                }));

                // Observe every branch before cleaning up their shared temporary directory.
                Task.WaitAll(buildingTask, landmarksTask, floorsTask);

                if(Directory.Exists(archiveDirectory)) throw new IOException("Temporary export directory already exists.");
                Directory.CreateDirectory(archiveDirectory);
                ownsArchiveDirectory = true;
                ZipFile.CreateFromDirectory(tempDirectory, temporaryArchive);
                progBox.Report(1);
                if(File.Exists(destination)) File.Replace(temporaryArchive, destination, null);
                else File.Move(temporaryArchive, destination);
            }
            finally
            {
                // Cleanup failures must not hide an export failure or invalidate a committed file.
                try { if(Directory.Exists(tempDirectory)) Directory.Delete(tempDirectory, true); }
                catch(IOException) { }
                catch(UnauthorizedAccessException) { }
                if(ownsArchiveDirectory)
                {
                    try { Directory.Delete(archiveDirectory, true); }
                    catch(IOException) { }
                    catch(UnauthorizedAccessException) { }
                }
            }
        }


        private string SerializeBuildingAttr(Building building, int crs)
        {
            var serializer = new JsonBuilder();

            serializer.StartObject();
            {
                serializer.WritePropertyPair(IMPJDefinitions.PROP_BUILDING_NAME, building.Name);
                serializer.WritePropertyPair(IMPJDefinitions.PROP_BUILDING_ADDRESS, building.Address);
                serializer.WritePropertyPair(IMPJDefinitions.PROP_PROJECT_CRS, crs);

                var calculatedCenter = new Point(0, 0);
                foreach(Point point in building.Outline)
                    calculatedCenter += (Vector)point;
                calculatedCenter.X /= building.Outline.Length;
                calculatedCenter.Y /= building.Outline.Length;
                serializer.WritePropertyPair(IMPJDefinitions.PROP_BUILDING_CENTER, 
                    calculatedCenter, IMPJDefinitions.EXPORT_LONLAT_PRECISION);

                var convertedList = new List<Point>();
                foreach(Point lonlat in building.Outline)
                    convertedList.Add(glSvc.ProjectToLocalSystem(lonlat, crs));
                serializer.WritePropertyPair(IMPJDefinitions.PROP_BUILDING_OUTLINE, 
                    convertedList, IMPJDefinitions.EXPORT_METER_PRECISION);
            }
            serializer.EndObject();

            return serializer.ToStringAndReset();
        }


        private string SerializeLandmarkGroupsAttr(IEnumerable<LandmarkGroup> groups,
            IReadOnlyDictionary<Floor, Matrix> transformerCache)
        {
            var serializer = new JsonBuilder();
            
            serializer.StartList();
            foreach(LandmarkGroup group in groups)
            {
                serializer.StartObject();
                {
                    serializer.WritePropertyPair(IMPJDefinitions.PROP_GROUP_TYPE, IMPJDefinitions.GROUP_TYPE_STRING[(int)group.Type]);
                    serializer.WritePropertyName(IMPJDefinitions.PROP_GROUP_EXITS);

                    serializer.StartList();
                    foreach(Landmark lm in group.Landmarks)
                    {
                        var transformer = transformerCache[lm.ParentFloor];

                        serializer.StartObject();
                        {
                            Point calculatedCenter = CoordTransformAlgorithms.CalculatePolygonCenter(lm.Outline); // Center

                            // 필드 계산
                            Point transformedLocation = transformer.Transform(calculatedCenter); // Location
                            double rotatedDirection = (-lm.Direction - lm.ParentFloor.MapImageRotation) * Math.PI / 180.0; // Direction
                            var transformedOutline = new List<Point>();                                 // Outline
                            foreach(Point pt in lm.Outline) transformedOutline.Add(transformer.Transform(pt));

                            serializer.WritePropertyPair(IMPJDefinitions.PROP_LANDMARK_PARENTFLOOR, lm.ParentFloor.Name);
                            serializer.WritePropertyPair(IMPJDefinitions.PROP_LANDMARK_ACCESSTYPE, lm.AccessType);
                            serializer.WritePropertyPair(IMPJDefinitions.PROP_LANDMARK_X, transformedLocation.X, IMPJDefinitions.EXPORT_METER_PRECISION);
                            serializer.WritePropertyPair(IMPJDefinitions.PROP_LANDMARK_Y, transformedLocation.Y, IMPJDefinitions.EXPORT_METER_PRECISION);
                            serializer.WritePropertyPair(IMPJDefinitions.PROP_LANDMARK_DIRECTION, new Point(Math.Cos(rotatedDirection), Math.Sin(rotatedDirection)));
                            serializer.WritePropertyPair(IMPJDefinitions.PROP_LANDMARK_OUTLINE, transformedOutline, IMPJDefinitions.EXPORT_METER_PRECISION);
                        }
                        serializer.EndObject();
                    }
                    serializer.EndList();
                }
                serializer.EndObject();
            }
            serializer.EndList();

            return serializer.ToStringAndReset();
        }


        private string SerializeFloorAttr(Floor floor, double reachableResolution, int crs, (int Width, int Height) imageSize)
        {
            var serializer = new JsonBuilder();

            serializer.StartObject();
            {
                double angle = -floor.MapImageRotation * Math.PI / 180.0;
                double imageWidth = floor.MapImage.PixelWidth;
                double imageHeight = floor.MapImage.PixelHeight;

                serializer.WritePropertyPair(IMPJDefinitions.PROP_FLOOR_NAME, floor.Name);
                serializer.WritePropertyPair(IMPJDefinitions.PROP_FLOOR_LEVEL, floor.ParentBuilding.Floors.IndexOf(floor) + 1);
                serializer.WritePropertyPair(IMPJDefinitions.PROP_FLOOR_HEIGHT, floor.Height 
                    ?? floor.ParentBuilding.DefaultFloorHeight, IMPJDefinitions.EXPORT_METER_PRECISION);

                double realWidth = imageWidth / floor.MapImagePPM;
                double realHeight = imageHeight / floor.MapImagePPM;

                Point projectedLoc = glSvc.ProjectToLocalSystem(new Point(floor.LeftLongitude, floor.BottomLatitude), crs);

                double cosT = Math.Cos(angle);
                double sinT = Math.Sin(angle);

                var corners = new Point[] { new(0, 0), new(realWidth, 0), new(0, realHeight), new(realWidth, realHeight) };

                double minX = double.PositiveInfinity;
                double minY = double.PositiveInfinity;
                foreach(var corner in corners)
                {
                    var rc = new Point(corner.X * cosT - corner.Y * sinT, corner.X * sinT + corner.Y * cosT);
                    double x = projectedLoc.X + rc.X;
                    double y = projectedLoc.Y + rc.Y;
                    if(x < minX) minX = x;
                    if(y < minY) minY = y;
                }

                serializer.WritePropertyPair(IMPJDefinitions.PROP_FLOOR_OFFSET, new Point(minX, minY), IMPJDefinitions.EXPORT_METER_PRECISION);

                serializer.WritePropertyName(IMPJDefinitions.PROP_FLOOR_IMAGE);
                serializer.StartObject(false);
                {
                    serializer.WritePropertyPair(IMPJDefinitions.PROP_FLOOR_IMAGE_TYPE, IMPJDefinitions.EXPORT_FLOOR_IMAGE_TYPE);

                    serializer.WritePropertyPair(IMPJDefinitions.PROP_FLOOR_IMAGE_WIDTH, imageSize.Width);
                    serializer.WritePropertyPair(IMPJDefinitions.PROP_FLOOR_IMAGE_HEIGHT, imageSize.Height);
                    serializer.WriteRoundTripPropertyPair(IMPJDefinitions.PROP_FLOOR_IMAGE_PPM, floor.MapImagePPM);
                }
                serializer.EndObject();

                serializer.WritePropertyName(IMPJDefinitions.PROP_FLOOR_OGM);
                serializer.StartObject(false);
                {
                    serializer.WriteRoundTripPropertyPair(IMPJDefinitions.PROP_FLOOR_OGM_RES, reachableResolution);
                }
                serializer.EndObject();
            }
            serializer.EndObject();

            return serializer.ToStringAndReset();
        }


        private (int Width, int Height) PackMapImage(BitmapSource source, double rotation, string filePath)
        {
            using Bitmap originalBitmap = source.ToBitmap();
            using Bitmap rotatedBitmap = ImageAlgorithms.GetRotatedBitmap(originalBitmap, rotation);
            rotatedBitmap.Save(filePath, ImageFormat.Png);
            return (rotatedBitmap.Width, rotatedBitmap.Height);
        }
    }
}
