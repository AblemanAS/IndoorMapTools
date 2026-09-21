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

using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Windows.Threading;
using IndoorMapTools.Helper;

namespace IndoorMapTools.Services.Presentation
{
    /// <summary>
    /// 백그라운드 작업을 수행하고 진행 상황을 보고하는 기능을 제공 (UI 바인딩 가능)
    /// </summary>
    [ObservableObject]
    public partial class BackgroundService : BackgroundWorker
    {
        /// <summary> 태스크 이름 </summary>
        [ObservableProperty] private string taskName;

        /// <summary> 태스크 진행률 (0 - 100) </summary>
        [ObservableProperty] private int progressPercentage;

        /// <summary> Progress가 없는 Task가 실행되고 있는지 </summary>
        [ObservableProperty] private bool progressIndeterminated;

        /// <summary> 최근 백그라운드 작업에서 발생한 예외 </summary>
        [ObservableProperty] private Exception lastError;

        /// <summary> 최근 태스크 작업 시간 </summary>
        public long EllapsedMilliseconds => stopwatch.ElapsedMilliseconds;
        public long WorkerElapsedMilliseconds { get; private set; }
        public long CompletionElapsedMilliseconds { get; private set; }
        public new bool IsBusy => runActive || base.IsBusy;

        private DoWorkEventHandler currentHandler;                      // 주 작업 핸들러
        private Action currentCompletion;
        private readonly Stopwatch stopwatch = new Stopwatch();         // 작업 시간 측정을 위한 스톱워치
        private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        private readonly object progressGate = new();
        private volatile object runToken;
        private volatile bool runActive;
        private bool acceptingProgress;

        public BackgroundService()
        {
            WorkerReportsProgress = true;

            // 주 작업 배정
            ProgressChanged += (sender, e) =>
            {
                if(!ReferenceEquals(e.UserState, runToken) || runToken == null) return;
                if(e.ProgressPercentage < ProgressPercentage) return;
                ProgressPercentage = e.ProgressPercentage;
                ProgressIndeterminated = false;
            };

            // 후속 작업 배정
            RunWorkerCompleted += (sender, e) =>
            {
                var completionWatch = Stopwatch.StartNew();
                Exception error = e.Error;
                try
                {
                    if(error == null && !e.Cancelled)
                        currentCompletion?.Invoke();
                }
                catch(Exception ex) { error = ex; }
                finally
                {
                    completionWatch.Stop();
                    CompletionElapsedMilliseconds = completionWatch.ElapsedMilliseconds;
                    stopwatch.Stop();
                    Debug.WriteLine($"Background Task [{TaskName}] Total: {EllapsedMilliseconds}ms, Worker: {WorkerElapsedMilliseconds}ms, UI completion: {CompletionElapsedMilliseconds}ms");
                    ReleaseTasks();
                    try { LastError = error; }
                    finally { ResetState(); }
                }
            };
        }


        /// <summary>
        /// 주어진 작업을 이 객체의 작업으로 지정하고 백그라운드에서 실행합니다.
        /// </summary>
        /// <param name="execute">실행할 작업</param>
        /// <param name="taskName">태스크 이름</param>
        public bool Run(Action execute, string taskName = "") => Run(execute, null, taskName);

        public bool Run(Action<IProgress<int>> execute, string taskName = "") => Run(execute, null, taskName);

        /// <summary>
        /// 주어진 작업 및 추가 작업을 이 객체의 작업으로 지정하여 
        /// 주 작업을 백그라운드에서 실행하고 완료 시 추가 작업을 실행합니다.
        /// </summary>
        /// <param name="execute">실행할 작업</param>
        /// <param name="executeOnCompleted">작업 완료 시 실행할 후속 작업 (UI 쓰레드에서 실행)</param>
        /// <param name="taskName">태스크 이름</param>
        public bool Run(Action execute, Action executeOnCompleted, string taskName = "")
            => Run(execute == null ? null : new Action<IProgress<int>>(_ => execute()), executeOnCompleted, taskName);

        public bool Run(Action<IProgress<int>> execute, Action executeOnCompleted, string taskName = "")
        {
            dispatcher.VerifyAccess();
            if(IsBusy || execute == null) return false;

            runActive = true;
            var token = new object();
            lock(progressGate)
            {
                runToken = token;
                acceptingProgress = true;
            }
            // The reporter belongs to this run; retained reporters cannot affect later work.
            var progress = new IntegerProgressBox(value =>
            {
                lock(progressGate)
                {
                    if(acceptingProgress && ReferenceEquals(runToken, token))
                        base.ReportProgress(value, token);
                }
            });
            currentHandler = (sender, e) =>
            {
                var workerWatch = Stopwatch.StartNew();
                try { execute(progress); }
                finally
                {
                    workerWatch.Stop();
                    WorkerElapsedMilliseconds = workerWatch.ElapsedMilliseconds;
                    lock(progressGate) acceptingProgress = false;
                }
            };
            DoWork += currentHandler;
            currentCompletion = executeOnCompleted;
            var previousContext = SynchronizationContext.Current;
            try
            {
                LastError = null;
                TaskName = taskName;
                ProgressPercentage = 0;
                ProgressIndeterminated = true;
                WorkerElapsedMilliseconds = CompletionElapsedMilliseconds = 0;
                stopwatch.Restart();
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                RunWorkerAsync();
            }
            catch
            {
                stopwatch.Stop();
                ReleaseTasks();
                ResetState();
                throw;
            }
            finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
            OnPropertyChanged(nameof(IsBusy));
            return true;
        }

        /// <summary>
        /// 현재 지정된 주 작업 및 추가 작업을 제거합니다.
        /// </summary>
        public void ClearTasks()
        {
            dispatcher.VerifyAccess();
            if(IsBusy) throw new InvalidOperationException("Cannot clear an active background task.");
            ReleaseTasks();
        }

        private void ReleaseTasks()
        {
            lock(progressGate)
            {
                acceptingProgress = false;
                runToken = null;
            }
            if(currentHandler != null) DoWork -= currentHandler;
            currentHandler = null;
            currentCompletion = null;
        }

        private void ResetState()
        {
            ProgressIndeterminated = false;
            ProgressPercentage = 0;
            TaskName = "";
            runActive = false;
            OnPropertyChanged(nameof(IsBusy));
        }
    }
}
