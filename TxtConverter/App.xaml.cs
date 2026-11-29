using System.Collections.Generic;
using System.Windows;
using TxtConverter.Services;

namespace TxtConverter;

public partial class App : Application {
    protected override void OnStartup(StartupEventArgs e) {
        base.OnStartup(e);
        // 1. Load Settings
        PreferenceManager.Instance.Load();
        // 2. Set Language
        var savedLang = PreferenceManager.Instance.GetLanguage();
        LanguageManager.Instance.SetLanguage(savedLang);
        // 3. Telemetry Hook: App Launch using the centralized current version
        TelemetryService.Instance.TrackEvent("app_launch", new Dictionary<string, object> {
            { "app_version", Core.ProjectConstants.CurrentVersion }
        });
        _ = System.Threading.Tasks.Task.Run(Core.Logic.Tokens.TokenCounter.WarmUp);
    }
}