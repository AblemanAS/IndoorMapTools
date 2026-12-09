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

using IndoorMapTools.Services.Infrastructure.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace IndoorMapTools
{
    public partial class App : Application
    {
        private readonly Services.Presentation.UnhandledExceptionHandler exceptionHandler;
        private readonly ConfigurationService configuration = new ConfigurationService();
        private AppSettings currentSettings = new AppSettings();
        private readonly CultureInfo startupCulture = CultureInfo.CurrentUICulture;

        public App()
        {
            exceptionHandler = new Services.Presentation.UnhandledExceptionHandler(this);
        }

        private readonly Tuple<string, string>[] CURSOR_DEFS =
        {
            Tuple.Create("StairCursor", "pack://application:,,,/Resources/stair.cur"),
            Tuple.Create("ElevatorCursor", "pack://application:,,,/Resources/elevator.cur"),
            Tuple.Create("EscalatorCursor", "pack://application:,,,/Resources/escalator.cur"),
            Tuple.Create("EntranceCursor", "pack://application:,,,/Resources/entrance.cur"),
            Tuple.Create("StationCursor", "pack://application:,,,/Resources/station.cur"),
            Tuple.Create("MarkCursor", "pack://application:,,,/Resources/mark.cur"),
            Tuple.Create("UnmarkCursor", "pack://application:,,,/Resources/unmark.cur")
        };

        // Return a detached edit copy so cancellation cannot change live settings.
        public AppSettings GetSettings()
        {
            Dispatcher.VerifyAccess();
            return ConfigurationService.Copy(currentSettings);
        }

        public void ApplySettings(AppSettings settings)
        {
            Dispatcher.VerifyAccess();
            var snapshot = ConfigurationService.Copy(settings);
            configuration.Save(snapshot);
            ApplyResources(snapshot);
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            bool loaded = false;
            try
            {
                ApplyResources(configuration.Load());
                loaded = true;
            }
            catch(Exception ex) when(ex is FormatException || ex is IOException || ex is UnauthorizedAccessException)
            {
                ApplyResources(new AppSettings());
                MessageBox.Show("Configuration could not be loaded. Default settings will be used.\n" +
                    "The existing configuration has not been changed.\n" + ex.Message,
                    "Configuration", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            if(loaded && !configuration.Exists)
            {
                try { configuration.Save(currentSettings); }
                catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException)
                {
                    MessageBox.Show("Settings were loaded but config.json could not be saved.\n" + ex.Message,
                        "Configuration", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }

            foreach((string name, string uri) in CURSOR_DEFS)
            {
                using var st = GetResourceStream(new Uri(uri)).Stream;
                Resources[name] = new Cursor(st, true);
            }
            var mainWindow = DependencyInjector.ServiceProvider.GetRequiredService<View.MainWindow>();
            mainWindow.Show();
        }

        private void ApplyResources(AppSettings settings)
        {
            settings.Validate();
            var source = settings.AlternativeTileSourceEnabled
                ? settings.TileSources.Single(item => item.Id == settings.SelectedTileSourceId) : null;
            var headers = source == null ? new Dictionary<string, string>() :
                new Dictionary<string, string>(source.Headers, StringComparer.OrdinalIgnoreCase);
            // Write defaults too, so disabling the alternative restores OSM immediately.
            Resources["TileSourceURL"] = source?.Url ?? "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
            Resources["TileSourceHeaders"] = new ReadOnlyDictionary<string, string>(headers);
            Resources["TileZoomOffset"] = source?.ZoomOffset ?? 0;
            Resources["TileMinZoom"] = source?.MinZoom ?? 0;
            Resources["TileMaxZoom"] = source?.MaxZoom ?? 19;
            Resources["FgaTwoOptMaxPasses"] = settings.FgaTwoOptMaxPasses;
            DependencyInjector.ServiceProvider.GetRequiredService<Services.Presentation.LocalizationService>().Culture =
                settings.CultureName == null ? startupCulture : CultureInfo.GetCultureInfo(settings.CultureName);
            currentSettings = settings;
        }
    }
}
