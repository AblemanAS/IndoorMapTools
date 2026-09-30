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
using IndoorMapTools.Services.Domain;
using IndoorMapTools.Services.Infrastructure.GeoLocation;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using Bitmap = System.Drawing.Bitmap;

namespace IndoorMapTools.Services.Infrastructure.IMPJ
{
    public class IMPJImportService
    {
        private readonly GeoLocationService glSvc;

        public IMPJImportService(GeoLocationService glSvc) => this.glSvc = glSvc;

        public Project Import(string filePath, Action<int> progressCb = null)
        {
            var resultProject = new Project();
            
            string tempDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
            var progBox = new IntegerProgressBox((p) => progressCb?.Invoke(p));

            try
            {
                // 임시 디렉토리 생성
                var tempDirInfo = Directory.CreateDirectory(tempDirectory);
                ZipFile.ExtractToDirectory(filePath, tempDirectory);

                // Building Attributes 역직렬화
                string buildingAttrText = File.ReadAllText(Path.Combine(tempDirectory, IMPJDefinitions.META_ATTR_FILE_NAME));
                DeserializeBuildingAttr(resultProject.Building, out int epsg, buildingAttrText);
                resultProject.CRS = epsg;
                progBox.Report(10);

                // Floors
                var dirs = tempDirInfo.GetDirectories();
                var importedFloors = new ImportedFloor[dirs.Length];
                int maximumProgress = dirs.Length + 1;
                int currentProgress = 0;

                Parallel.For(0, dirs.Length, floorIndex =>
                {
                    var floorDir = dirs[floorIndex];

                    // Map Image 로 Floor 생성
                    var curFloor = new Floor("", resultProject.Building, // 임시 이름 -> 나중에 정렬 후 부여
                        ImageAlgorithms.BitmapImageFromFile(Path.Combine(floorDir.FullName, 
                        IMPJDefinitions.FLOOR_IMAGE_FILE_NAME)), 0.0, 0.0);

                    // Floor Attributes 역직렬화
                    string floorAttrText = File.ReadAllText(Path.Combine(floorDir.FullName, IMPJDefinitions.FLOOR_ATTR_FILE_NAME));
                    var floorAttr = DeserializeFloorAttr(curFloor, floorAttrText, resultProject.CRS);

                    // Reachable 언팩
                    var rawBitmap = new Bitmap(Path.Combine(floorDir.FullName, IMPJDefinitions.FLOOR_OGM_FILE_NAME));
                    SetReachableFromImportedOgm(curFloor, rawBitmap, floorAttr);

                    importedFloors[floorIndex] = new ImportedFloor(curFloor, floorAttr, floorIndex);

                    int progress = Interlocked.Increment(ref currentProgress);
                    progBox.Report(10 + 90 * progress / maximumProgress);
                });

                // Floor 순서 정렬 및 Building에 추가
                Array.Sort(importedFloors, (left, right) =>
                {
                    int levelCompare = left.Attributes.Level.CompareTo(right.Attributes.Level);
                    return levelCompare != 0
                        ? levelCompare
                        : left.DirectoryIndex.CompareTo(right.DirectoryIndex);
                });
                var floorNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var importedFloor in importedFloors)
                {
                    if(!floorNames.Add(importedFloor.Floor.Name))
                        throw new InvalidDataException("Duplicate floor name in IMPJ metadata.");
                    resultProject.Building.AddFloor(importedFloor.Floor);
                }

                if(TryGetConsistentResolution(importedFloors, out double reachableResolution))
                    resultProject.ReachableResolution = reachableResolution;

                // Landmarks Attributes 역직렬화
                string landmarkAttrText = File.ReadAllText(Path.Combine(tempDirectory, IMPJDefinitions.LANDMARKS_ATTR_FILE_NAME));
                DeserializeLandmarkGroupsAttr(resultProject.Building, landmarkAttrText, resultProject.Namespace);
                progBox.Report(100);

                // NameSpace 입력
                var allLandmarks = new List<Landmark>();
                foreach(Floor curFloor in resultProject.Building.Floors)
                    foreach(Landmark curLandmark in curFloor.Landmarks)
                        allLandmarks.Add(curLandmark);

                resultProject.Namespace[nameof(Floor)] = GetHighestId(resultProject.Building.Floors, nameof(Floor));
                foreach(string typeStr in Enum.GetNames(typeof(LandmarkType)))
                {
                    resultProject.Namespace[typeStr + IMPJDefinitions.IMPORT_GROUP_PREFIX] = 
                        GetHighestId(resultProject.Building.LandmarkGroups, typeStr + IMPJDefinitions.IMPORT_GROUP_PREFIX);
                    resultProject.Namespace[typeStr] = GetHighestId(allLandmarks, typeStr);
                }

            return resultProject;
            }
            finally
            {
                // Cleanup must not replace the import outcome with a temporary-file error.
                try { if(Directory.Exists(tempDirectory)) Directory.Delete(tempDirectory, true); }
                catch(IOException) { }
                catch(UnauthorizedAccessException) { }
            }
        }


        private void SetReachableFromImportedOgm(Floor floor, Bitmap rawBitmap, FloorImportAttributes floorAttr)
        {
            if(floorAttr.OgmResolution.HasValue)
            {
                double reachableScale = 1.0 / floorAttr.OgmResolution.Value / floor.MapImagePPM;
                bool matchesCeilGrid =
                    rawBitmap.Width == Math.Max(1, (int)Math.Ceiling(floor.MapImage.PixelWidth * reachableScale)) &&
                    rawBitmap.Height == Math.Max(1, (int)Math.Ceiling(floor.MapImage.PixelHeight * reachableScale));

                if(!matchesCeilGrid)
                    matchesCeilGrid = IsRoundedGridCompatible(floor.MapImage.PixelWidth, floor.MapImage.PixelHeight,
                        rawBitmap.Width, rawBitmap.Height, floorAttr.OgmResolution.Value, floor.MapImagePPM);

                floor.Reachable = matchesCeilGrid
                    ? ReachableAlgorithms.BuildReachablefromOGM(rawBitmap,
                        floor.MapImage.PixelWidth, floor.MapImage.PixelHeight, reachableScale)
                    : ReachableAlgorithms.BuildReachablefromOGM(rawBitmap,
                        floor.MapImage.PixelWidth, floor.MapImage.PixelHeight);
            }
            else
            {
                floor.Reachable = ReachableAlgorithms.BuildReachablefromOGM(rawBitmap,
                    floor.MapImage.PixelWidth, floor.MapImage.PixelHeight);
            }
        }


        private static bool IsRoundedGridCompatible(int width, int height, int gridWidth, int gridHeight,
            double resolution, double ppm)
        {
            // Older exports rounded both operands to 12 fractional digits.
            const double halfDecimalUnit = 0.5e-12;
            const double arithmeticMargin = 8 * 2.2204460492503131e-16;
            if(!(resolution > halfDecimalUnit) || !(ppm > halfDecimalUnit) ||
                double.IsInfinity(resolution) || double.IsInfinity(ppm)) return false;

            double minScale = 1.0 / (resolution + halfDecimalUnit) / (ppm + halfDecimalUnit);
            double maxScale = 1.0 / (resolution - halfDecimalUnit) / (ppm - halfDecimalUnit);
            if(!(minScale > 0) || double.IsInfinity(maxScale)) return false;
            minScale *= 1 - arithmeticMargin;
            maxScale *= 1 + arithmeticMargin;

            // Both axes must admit the same scale: gridSize - 1 < imageSize * scale <= gridSize.
            double lower = Math.Max((gridWidth - 1.0) / width, (gridHeight - 1.0) / height);
            double upper = Math.Min(gridWidth / (double)width, gridHeight / (double)height);
            return upper > lower && maxScale > lower && minScale <= upper;
        }


        private void DeserializeBuildingAttr(Building building, out int epsg, string jsonText)
        {
            Dictionary<string, object> jsonDict = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(jsonText);
            building.Name = (string)jsonDict[IMPJDefinitions.PROP_BUILDING_NAME];
            building.Address = (string)jsonDict[IMPJDefinitions.PROP_BUILDING_ADDRESS];

            // IMPJ 호환성!!! #######################
            epsg = IMPJDefinitions.IMPORT_DEFAULT_EPSG;
            if(jsonDict.TryGetValue(IMPJDefinitions.PROP_PROJECT_CRS, out var crsValue))
            {
                double code = ReadFiniteDouble(crsValue, "EPSG");
                if(code != Math.Truncate(code) || code < 0 || code > int.MaxValue)
                    throw new InvalidDataException("EPSG must be a non-negative integer.");
                epsg = (int)code;
            }

            var rawListOutline = (ArrayList)jsonDict[IMPJDefinitions.PROP_BUILDING_OUTLINE];
            building.Outline = new Point[rawListOutline.Count];

            for(int i = 0; i < rawListOutline.Count; i++)
            {
                var rawNode = (ArrayList)rawListOutline[i];
                building.Outline[i] = new Point(ReadFiniteDouble(rawNode[0], "building outline X"),
                    ReadFiniteDouble(rawNode[1], "building outline Y"));
            }

            building.Outline = glSvc.ProjectToGlobalSystem(building.Outline, epsg);
            foreach(var point in building.Outline)
            {
                ReadFiniteDouble(point.X, "projected building outline X");
                ReadFiniteDouble(point.Y, "projected building outline Y");
            }
        }


        private void DeserializeLandmarkGroupsAttr(Building building, string jsonText, Dictionary<string, int> namespaceMap)
        {
            foreach(Dictionary<string, object> landmarkGroup in new JavaScriptSerializer().Deserialize<ArrayList>(jsonText))
            {
                string curGroupTypeJsonStr = (string)landmarkGroup[IMPJDefinitions.PROP_GROUP_TYPE];
                var curGroupType = (LandmarkType)IMPJDefinitions.GROUP_TYPE_STRING.IndexOf(curGroupTypeJsonStr);
                if((int)curGroupType < 0)
                    throw new InvalidDataException("Unknown landmark group type in IMPJ metadata.");
                string curLandmarkGroupName = EntityNamer.GetNumberedLandmarkGroupName(namespaceMap, curGroupType);
                var curGroup = new LandmarkGroup(curLandmarkGroupName, building, curGroupType);
                building.AddLandmarkGroup(curGroup);

                var landmarksJsonList = (ArrayList)landmarkGroup[IMPJDefinitions.PROP_GROUP_EXITS];
                foreach(Dictionary<string, object> curLandmarkJsonDict in landmarksJsonList)
                {
                    string curLandmarkFloorName = (string)curLandmarkJsonDict[IMPJDefinitions.PROP_LANDMARK_PARENTFLOOR];
                    bool foundFloor = false;
                    foreach(var curFloor in building.Floors)
                    {
                        if(curFloor.Name == curLandmarkFloorName)
                        {
                            foundFloor = true;
                            double mapImageHeight = curFloor.MapImage.PixelHeight;
                            double ppm = curFloor.MapImagePPM;

                            // 랜드마크 픽셀 좌표 계산
                            var curLandmarkLocX = ReadFiniteDouble(ReadFiniteDouble(curLandmarkJsonDict[IMPJDefinitions.PROP_LANDMARK_X], "landmark X") * ppm, "landmark pixel X");
                            var curLandmarkLocY = ReadFiniteDouble(mapImageHeight - ReadFiniteDouble(curLandmarkJsonDict[IMPJDefinitions.PROP_LANDMARK_Y], "landmark Y") * ppm, "landmark pixel Y");

                            // 랜드마크 생성 및 포함
                            var curLandmark = new Landmark(EntityNamer.GetNumberedLandmarkName(namespaceMap, curGroupType), 
                                curGroup, curFloor, new Point(curLandmarkLocX, curLandmarkLocY));
                            curGroup.AddLandmark(curLandmark);
                            curFloor.AddLandmark(curLandmark);

                            // 접근 유형
                            double accessType = ReadFiniteDouble(curLandmarkJsonDict[IMPJDefinitions.PROP_LANDMARK_ACCESSTYPE], "landmark access type");
                            if(accessType != -1 && accessType != 0 && accessType != 1)
                                throw new InvalidDataException("Landmark access type must be -1, 0 or 1.");
                            curLandmark.AccessType = (int)accessType;

                            // 방향
                            var directionList = (ArrayList)curLandmarkJsonDict[IMPJDefinitions.PROP_LANDMARK_DIRECTION];
                            curLandmark.Direction = (int)(Math.Atan2(ReadFiniteDouble(directionList[1], "direction Y"),
                                ReadFiniteDouble(directionList[0], "direction X")) * -180.0 / Math.PI);

                            // 외곽선
                            var outlineList = (ArrayList)curLandmarkJsonDict[IMPJDefinitions.PROP_LANDMARK_OUTLINE];
                            curLandmark.Outline = new Point[outlineList.Count];
                            for(int i = 0; i < outlineList.Count; i++)
                            {
                                curLandmark.Outline[i].X = ReadFiniteDouble(ReadFiniteDouble(((ArrayList)outlineList[i])[0], "outline X") * ppm, "outline pixel X");
                                curLandmark.Outline[i].Y = ReadFiniteDouble(mapImageHeight - ReadFiniteDouble(((ArrayList)outlineList[i])[1], "outline Y") * ppm, "outline pixel Y");
                            }

                            break;
                        }
                    }
                    if(!foundFloor)
                        throw new InvalidDataException("Landmark references a floor that does not exist.");
                }
            }
        }


        private FloorImportAttributes DeserializeFloorAttr(Floor floor, string jsonText, int crs)
        {
            var serializer = new JavaScriptSerializer();

            Dictionary<string, object> jsonDict = serializer.Deserialize<Dictionary<string, object>>(jsonText);
            floor.Name = (string)jsonDict[IMPJDefinitions.PROP_FLOOR_NAME];
            if(string.IsNullOrWhiteSpace(floor.Name))
                throw new InvalidDataException("Floor name must not be empty.");
            float floorHeight = Convert.ToSingle(jsonDict[IMPJDefinitions.PROP_FLOOR_HEIGHT]);
            if(float.IsNaN(floorHeight) || float.IsInfinity(floorHeight))
                throw new InvalidDataException("Floor height must be finite.");
            floor.Height = floorHeight;
            var rawOffset = (ArrayList)jsonDict[IMPJDefinitions.PROP_FLOOR_OFFSET];
            var localOffset = new Point(ReadFiniteDouble(rawOffset[0], "floor offset X"), ReadFiniteDouble(rawOffset[1], "floor offset Y"));
            var globalOffset = glSvc.ProjectToGlobalSystem(localOffset, crs);
            floor.LeftLongitude = ReadFiniteDouble(globalOffset.X, "floor longitude");
            floor.BottomLatitude = ReadFiniteDouble(globalOffset.Y, "floor latitude");
            var curFloorImageJsonDict = (Dictionary<string, object>)jsonDict[IMPJDefinitions.PROP_FLOOR_IMAGE];
            floor.MapImagePPM = ReadFiniteDouble(curFloorImageJsonDict[IMPJDefinitions.PROP_FLOOR_IMAGE_PPM], "image PPM");
            if(floor.MapImagePPM <= 0)
                throw new InvalidDataException("Image PPM must be greater than zero.");

            double? ogmResolution = null;
            if(jsonDict.TryGetValue(IMPJDefinitions.PROP_FLOOR_OGM, out var ogmValue))
            {
                if(ogmValue is not Dictionary<string, object> curFloorOgmJsonDict)
                    throw new InvalidDataException("Invalid OGM metadata.");
                if(curFloorOgmJsonDict.TryGetValue(IMPJDefinitions.PROP_FLOOR_OGM_RES, out var resolutionValue))
                {
                    double parsedResolution = ReadFiniteDouble(resolutionValue, "OGM resolution");
                    if(parsedResolution <= 0) throw new InvalidDataException("OGM resolution must be greater than zero.");
                    ogmResolution = parsedResolution;
                }
            }

            if(ogmResolution.HasValue)
            {
                double scale = ReadFiniteDouble(1.0 / ogmResolution.Value / floor.MapImagePPM, "OGM scale");
                if(scale <= 0) throw new InvalidDataException("OGM scale must be greater than zero.");
            }

            return new FloorImportAttributes(Convert.ToInt32(jsonDict[IMPJDefinitions.PROP_FLOOR_LEVEL]), ogmResolution);
        }

        private static double ReadFiniteDouble(object value, string field)
        {
            if(value == null || value is bool)
                throw new InvalidDataException("Missing or invalid numeric field: " + field);
            double number;
            try { number = Convert.ToDouble(value); }
            catch(Exception ex) when(ex is FormatException || ex is InvalidCastException || ex is OverflowException)
            { throw new InvalidDataException("Invalid numeric field: " + field, ex); }
            if(double.IsNaN(number) || double.IsInfinity(number))
                throw new InvalidDataException("Non-finite numeric field: " + field);
            return number;
        }


        private bool TryGetConsistentResolution(IEnumerable<ImportedFloor> importedFloors, out double resolution)
        {
            const double tolerance = 1e-9;
            double? firstResolution = null;

            foreach(var importedFloor in importedFloors)
            {
                if(!importedFloor.Attributes.OgmResolution.HasValue) continue;

                double currentResolution = importedFloor.Attributes.OgmResolution.Value;
                if(!firstResolution.HasValue)
                {
                    firstResolution = currentResolution;
                    continue;
                }

                if(Math.Abs(currentResolution - firstResolution.Value) > tolerance)
                {
                    resolution = default;
                    return false;
                }
            }

            if(!firstResolution.HasValue)
            {
                resolution = default;
                return false;
            }

            resolution = firstResolution.Value;
            return true;
        }


        private int GetHighestId(IEnumerable entityList, string suffix)
        {
            int maxEntityId = 0;
            foreach(Entity curEntity in entityList)
            {
                if(curEntity.Name.StartsWith(suffix) && curEntity.Name.Length > suffix.Length)
                {
                    try
                    {
                        int entityNumber = Convert.ToInt32(curEntity.Name.Substring(suffix.Length));
                        if(entityNumber > maxEntityId) maxEntityId = entityNumber;
                    }
                    catch { }
                }
            }

            return maxEntityId;
        }


        private readonly struct ImportedFloor
        {
            public ImportedFloor(Floor floor, FloorImportAttributes attributes, int directoryIndex)
            {
                Floor = floor;
                Attributes = attributes;
                DirectoryIndex = directoryIndex;
            }

            public Floor Floor { get; }
            public FloorImportAttributes Attributes { get; }
            public int DirectoryIndex { get; }
        }


        private readonly struct FloorImportAttributes
        {
            public FloorImportAttributes(int level, double? ogmResolution)
            {
                Level = level;
                OgmResolution = ogmResolution;
            }

            public int Level { get; }
            public double? OgmResolution { get; }
        }
    }
}
