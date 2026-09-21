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

namespace IndoorMapTools.Helper
{
    /// <summary>
    /// 병렬실행 시 진행률 보고를 위한, thread-safe 누적식 진행률 박스. 
    /// total 값에 따라 매번 백분율을 계산하여 정수로 cast하고, 
    /// 그 값이 변할 때마다 onProgressChanged를 실행. 
    /// UI 쓰레드 마샬링은 하지 않으므로, UI 반영을 위해서는 외부에서 Dispatcher 사용 필요.
    /// </summary>
    public class CumulativeProgressBox : IProgress<int>
    {
        /// <summary> 진행률이 변경될 때 호출되는 액션 </summary>
        private readonly Action<int> onProgressChanged;
        private readonly object lockObject = new(); // 쓰레드 세이프를 위한 락 오브젝트
        private readonly int total;
        private int currentProgress;
        private int lastProgressPercentage;

        /// <param name="total">최대 진행률</param>
        /// <param name="onProgressChanged">백분율 진행률 변화 시 콜백</param>
        public CumulativeProgressBox(int total, Action<int> onProgressChanged)
        {
            if(total <= 0) throw new ArgumentOutOfRangeException(nameof(total));
            this.total = total;
            this.onProgressChanged = onProgressChanged;
            lastProgressPercentage = 0;
        }

        /// <summary>
        /// 진행률을 초기화
        /// </summary>
        public void Reset()
        {
            lock(lockObject)
            {
                lastProgressPercentage = currentProgress = 0;
            }
        }

        /// <summary>
        /// 진행률을 누적
        /// </summary>
        /// <param name="progress">누적할 진행률 값</param>
        public void Report(int cumulativeDelta)
        {
            if(cumulativeDelta < 0) throw new ArgumentOutOfRangeException(nameof(cumulativeDelta));
            bool progressChanged = false;
            int currentProgressPercentage;

            lock(lockObject)
            {
                currentProgress = (int)Math.Min(total, (long)currentProgress + cumulativeDelta);
                currentProgressPercentage = (int)(100L * currentProgress / total);
                if(currentProgressPercentage > lastProgressPercentage)
                {
                    lastProgressPercentage = currentProgressPercentage;
                    progressChanged = true;
                }
            }

            // 백분율 진행률이 변경되었을 때만 액션 호출
            if(progressChanged) onProgressChanged?.Invoke(currentProgressPercentage);
        }
    }
}
