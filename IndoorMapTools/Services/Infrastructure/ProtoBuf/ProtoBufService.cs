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

using IndoorMapTools.Model;
using IndoorMapTools.Services.Application;
using ProtoBuf.Meta;
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;

namespace IndoorMapTools.Services.Infrastructure.ProtoBuf
{
    /// <summary>
    /// 프로젝트 데이터를 바이너리 형식으로 저장하고 로드하는 기능을 제공
    /// </summary>
    public class ProtoBufService : IProjectPersistenceService
    {
        private readonly RuntimeTypeModel protoBufModel;

        // 정의된 모델 설정에 따라 ProtoBufModel을 초기화
        public ProtoBufService()
        {
            protoBufModel = RuntimeTypeModel.Create();

            // MEMBERS_DEFINITIONS 에 따라 필드 추가
            foreach(var (type, members) in ProtoBufDefinitions.MEMBERS_DEFINITIONS)
            {
                var metadata = protoBufModel.Add(type, false);
                for(int i = 0; i < members.Length; i++)
                {
                    if(members[i] != null && members[i].Length > 0)
                    {
                        if(members[i][0] == '&') // 참조 필드 처리
                        {
                            if(members[i].Length < 2) continue;
                            var vMember = metadata.AddField(i + 1, members[i].Substring(1));
                            vMember.AsReference = true;
                        }
                        else metadata.AddField(i + 1, members[i]);
                    }
                }
            }

            // SURROGATE_DEFINITIONS 에 따라 서로게이트 추가
            foreach(var surrogate in ProtoBufDefinitions.SURROGATE_DEFINITIONS)
                protoBufModel.Add(surrogate.Key, false).SetSurrogate(surrogate.Value);
        }

        /// <summary>
        /// 주어진 파일 경로에서 프로젝트 데이터를 로드
        /// </summary>
        /// <param name="filePath">프로젝트 파일 경로</param>
        /// <returns>로드된 프로젝트 객체</returns>
        public Project LoadProject(string filePath)
        {
            using var fs = File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if(fs.Length == 0) throw new InvalidDataException("The project file is empty.");
            var project = (Project)protoBufModel.Deserialize(fs, null, typeof(Project));
            if(project?.Building == null) throw new InvalidDataException("The project data is missing.");
            ValidateProject(project);
            return project;
        }

        private static void ValidateProject(Project project)
        {
            if(!IsFinite(project.ReachableResolution) || project.ReachableResolution <= 0)
                throw new InvalidDataException("Invalid reachable resolution.");
            var building = project.Building;
            if(!IsFinite(building.DefaultFloorHeight))
                throw new InvalidDataException("Invalid default floor height.");
            ValidatePoints(building.Outline);
            var floors = new HashSet<Floor>();
            var floorLandmarks = new HashSet<Landmark>();
            foreach(var floor in building.Floors)
            {
                if(floor == null || !floors.Add(floor) || !ReferenceEquals(floor.ParentBuilding, building))
                    throw new InvalidDataException("Invalid floor ownership.");
                if(!IsFinite(floor.MapImagePPM) || floor.MapImagePPM <= 0 ||
                    !IsFinite(floor.MapImageRotation) || !IsFinite(floor.LeftLongitude) ||
                    !IsFinite(floor.BottomLatitude) || (floor.Height.HasValue && !IsFinite(floor.Height.Value)))
                    throw new InvalidDataException("Invalid floor geometry.");
                if(floor.MapImage == null || floor.Reachable == null)
                    throw new InvalidDataException("Missing floor image.");
                bool sameSize = floor.Reachable.Dispatcher.Invoke(() =>
                    floor.Reachable.PixelWidth == floor.MapImage.PixelWidth &&
                    floor.Reachable.PixelHeight == floor.MapImage.PixelHeight);
                if(!sameSize) throw new InvalidDataException("Floor and reachable image sizes differ.");
                foreach(var landmark in floor.Landmarks)
                {
                    if(landmark == null || !floorLandmarks.Add(landmark) || !ReferenceEquals(landmark.ParentFloor, floor))
                        throw new InvalidDataException("Invalid landmark floor ownership.");
                    if(landmark.AccessType < -1 || landmark.AccessType > 1)
                        throw new InvalidDataException("Invalid landmark access type.");
                    ValidatePoints(landmark.Outline);
                }
            }
            var groups = new HashSet<LandmarkGroup>();
            var groupLandmarks = new HashSet<Landmark>();
            foreach(var group in building.LandmarkGroups)
            {
                if(group == null || !groups.Add(group) || !ReferenceEquals(group.ParentBuilding, building) ||
                    !Enum.IsDefined(typeof(LandmarkType), group.Type))
                    throw new InvalidDataException("Invalid landmark group.");
                foreach(var landmark in group.Landmarks)
                    if(landmark == null || !groupLandmarks.Add(landmark) || !ReferenceEquals(landmark.ParentGroup, group))
                        throw new InvalidDataException("Invalid landmark group ownership.");
            }
            if(!floorLandmarks.SetEquals(groupLandmarks))
                throw new InvalidDataException("Landmark floor and group memberships differ.");
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        private static void ValidatePoints(Point[] points)
        {
            // Empty and unfinished outlines remain valid editing states.
            if(points == null) return;
            foreach(var point in points)
                if(!IsFinite(point.X) || !IsFinite(point.Y))
                    throw new InvalidDataException("Invalid outline coordinate.");
        }


        /// <summary>
        /// 주어진 파일 경로에 프로젝트 데이터를 저장
        /// 임시 파일 저장 완료 후 대상 파일에 반영
        /// </summary>
        /// <param name="project">저장할 프로젝트 객체</param>
        /// <param name="filePath">저장할 파일 경로</param>
        public void SaveProject(Project project, string filePath)
        {
            string destination = Path.GetFullPath(filePath);
            string temporary = Path.Combine(Path.GetDirectoryName(destination), ".imt-save-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool ownsTemporary = false;
            try
            {
                using(var fs = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    ownsTemporary = true;
                    protoBufModel.Serialize(fs, project);
                }

                if(File.Exists(destination)) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
                ownsTemporary = false;
            }
            finally
            {
                if(ownsTemporary)
                {
                    // Cleanup must not replace the original save exception.
                    try { File.Delete(temporary); }
                    catch(IOException) { }
                    catch(UnauthorizedAccessException) { }
                }
            }
        }
    }
}
