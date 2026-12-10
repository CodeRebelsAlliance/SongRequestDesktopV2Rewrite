using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SongRequestDesktopV2Rewrite;

public partial class YoutubeFormInterop
{
    private async Task<object> ToggleSendinAsync()
    {
        try
        {
            var cfg = ConfigService.Instance.Current;
            if (cfg == null) return new { error = "No config" };
            var fts = new FetchingService(cfg.BearerToken);
            var result = await fts.SendRequest("toggle").ConfigureAwait(false);
            return new { success = true, response = result };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private async Task<object> GetSendinStatusAsync()
    {
        try
        {
            var cfg = ConfigService.Instance.Current;
            if (cfg == null) return new { error = "No config" };
            var fts = new FetchingService(cfg.BearerToken);
            var result = await fts.SendRequest("get-sendin-allowed").ConfigureAwait(false);
            var jsonArray = Newtonsoft.Json.Linq.JArray.Parse(result);
            bool allowed = jsonArray.Count > 0 && jsonArray[0].ToObject<bool>();
            return new { sendinAllowed = allowed };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private object OpenAuthUrl()
    {
        try
        {
            var address = ConfigService.Instance.Current?.Address ?? "http://127.0.0.1:5000";
            var url = $"https://schuelerapp.by-cra.net/sign-jwt?audience={Uri.EscapeDataString(address)}";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            return new { success = true };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private object GetStartupData()
    {
        var state = LaunchOptionsStorage.Load();
        return new
        {
            version = AppInfo.version,
            // True once the startup flow (mode + cookie decision) has completed.
            // A page that is recreated later in the same app session must not run
            // the splash/launch/auth sequence again.
            setupComplete = _ytForm.SetupComplete,
            cookieBrowser = ConfigService.Instance.Current?.CookieBrowser ?? string.Empty,
            autoGrabCookies = ConfigService.Instance.Current?.AutoGrabCookies ?? false,
            newLaunchExperience = ConfigService.Instance.Current?.NewLaunchExperience ?? false,
            // The mode the app was last configured for; the new launch experience
            // starts here instead of showing the picker.
            defaultMode = ConfigService.Instance.Current?.OperatingMode ?? "SongRequests",
            launchOptions = new
            {
                rememberSelection = state.RememberSelection,
                lastSelectedMode = state.LastSelectedMode.ToString()
            }
        };
    }

    /// <summary>Remembers which browser the user imports YouTube cookies from.</summary>
    private object SaveCookieBrowser(JObject msg)
    {
        try
        {
            var browser = msg["browser"]?.ToString() ?? string.Empty;
            ConfigService.Instance.Update(cfg => cfg.CookieBrowser = browser);

            // Keep the settings picker in sync with the startup prompt.
            SendEvent("cookieBrowserChanged", new { browser });
            return new { success = true, browser };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private object SaveLaunchOptions(JObject msg)
    {
        try
        {
            var state = LaunchOptionsStorage.Load();
            if (msg.TryGetValue("rememberSelection", out var rs))
                state.RememberSelection = rs.ToObject<bool>();
            if (msg.TryGetValue("lastSelectedMode", out var lm))
            {
                if (Enum.TryParse<StartupMode>(lm.ToString(), true, out var mode))
                    state.LastSelectedMode = mode;
            }
            LaunchOptionsStorage.Save(state);
            return new { success = true };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private async Task<object> TriggerAuthAsync()
    {
        // Browser selection is required; the web UI shows a picker.
        await Task.CompletedTask;
        return new { success = false, needsBrowser = true, browsers = YoutubeCookieService.SupportedBrowsers };
    }

    private object GetAuthBrowsers()
    {
        // Mobile has no desktop browsers to import from: it signs in in-app.
        var browsers = AuthBrowsersProvider?.Invoke() ?? new List<string>(YoutubeCookieService.SupportedBrowsers);
        return new { browsers, signInSupported = SignInAsync != null };
    }

    private object GetToolStatus()
    {
        if (!ToolManager.IsSupported)
        {
            // Nothing to install on this host: report "nothing missing" so no
            // prompt appears, and say why for the settings UI.
            return new
            {
                supported = false,
                ffmpeg = new { found = false, path = "" },
                ffprobe = new { found = false, path = "" },
                ytDlp = new { found = false, path = "" },
                audioReady = true,
                allPresent = true,
                toolsDirectory = ""
            };
        }

        var status = ToolManager.GetStatus();
        return new
        {
            supported = true,
            ffmpeg = new { found = status.Ffmpeg.Found, path = status.Ffmpeg.Path ?? "" },
            ffprobe = new { found = status.Ffprobe.Found, path = status.Ffprobe.Path ?? "" },
            ytDlp = new { found = status.YtDlp.Found, path = status.YtDlp.Path ?? "" },
            audioReady = status.AudioReady,
            allPresent = status.AllPresent,
            toolsDirectory = ToolManager.ResolveTargetDirectory()
        };
    }

    private object StartToolDownload(JObject msg)
    {
        try
        {
            bool ffmpeg = msg["ffmpeg"]?.ToObject<bool>() ?? false;
            bool ytDlp = msg["ytDlp"]?.ToObject<bool>() ?? false;
            if (!ffmpeg && !ytDlp) return new { error = "Nothing selected to download" };

            _ = Task.Run(async () =>
            {
                try
                {
                    if (ffmpeg) await ToolManager.InstallFfmpegAsync(p => SendEvent("toolProgress", p)).ConfigureAwait(false);
                    if (ytDlp) await ToolManager.InstallYtDlpAsync(p => SendEvent("toolProgress", p)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    SendEvent("toolProgress", new ToolInstallProgress { Tool = "tools", Stage = "error", Message = ex.Message });
                }
                finally
                {
                    SendEvent("toolStatus", GetToolStatus());
                }
            });

            return new { success = true, started = true };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private object GetAiVocalModelStatus()
    {
        var statuses = AiVocalModelManager.Instance.GetStatus();
        var cfg = ConfigService.Instance.Current;
        return new
        {
            supported = AiVocalSeparationFactory.IsSupported,
            backend = AiVocalSeparationFactory.BackendName,
            enabled = cfg?.EnhancedVocalRemoval == true,
            selectedModelId = cfg?.AiVocalModelId ?? AiVocalModelCatalog.DefaultId,
            directory = AiVocalModelManager.Instance.Directory,
            installedBytes = AiVocalModelManager.Instance.InstalledBytes,
            models = statuses.Select(s => new
            {
                id = s.Model.Id,
                name = s.Model.Name,
                description = s.Model.Description,
                fileName = s.Model.FileName,
                url = s.Model.DownloadUrl,
                sizeBytes = s.Model.SizeBytes,
                sizeLabel = s.Model.SizeLabel,
                qualityRating = s.Model.QualityRating,
                performanceRating = s.Model.PerformanceRating,
                qualityLabel = s.Model.QualityLabel,
                performanceLabel = s.Model.PerformanceLabel,
                ratingLabel = s.Model.RatingLabel,
                license = s.Model.License,
                recommended = s.Model.Recommended,
                installed = s.Installed,
                path = s.Path ?? "",
                installedBytes = s.InstalledBytes,
                installedUtc = s.InstalledUtc,
                sha256 = s.Sha256 ?? ""
            }).ToList()
        };
    }

    private bool IsAiVocalActive()
    {
        try
        {
            var cfg = ConfigService.Instance.Current;
            if (cfg?.EnhancedVocalRemoval != true) return false;
            if (cfg.AiDisclaimerAccepted != true) return false;
            if (!AiVocalSeparationFactory.IsSupported) return false;
            return AiVocalModelManager.Instance.TryGetInstalledModel(cfg.AiVocalModelId, out _);
        }
        catch { return false; }
    }

    private string AiVocalModelName()
    {
        try
        {
            var cfg = ConfigService.Instance.Current;
            return AiVocalModelCatalog.Find(cfg?.AiVocalModelId)?.Name ?? "";
        }
        catch { return ""; }
    }

    private void SendAiVocalModeChanged()
    {
        var data = new
        {
            active = IsAiVocalActive(),
            modelName = AiVocalModelName()
        };
        try { SendEvent("aiVocalModeChanged", data); } catch { }
        try { MusicPlayerSendEvent("aiVocalModeChanged", data); } catch { }
    }

    private object StartAiVocalModelDownload(JObject msg)
    {
        var modelId = msg["modelId"]?.ToString();
        if (AiVocalModelCatalog.Find(modelId) == null)
            return new { error = "Unknown AI vocal model" };

        _ = Task.Run(async () =>
        {
            try
            {
                bool ok = await AiVocalModelManager.Instance.InstallAsync(
                    modelId!,
                    p =>
                    {
                        var data = new
                        {
                            modelId = p.ModelId,
                            stage = p.Stage,
                            percent = p.Percent,
                            message = p.Message
                        };
                        SendEvent("aiModelProgress", data);
                        MusicPlayerSendEvent("aiModelProgress", data);
                    }).ConfigureAwait(false);

                if (ok)
                    KaraokeVersionService.Instance.ClearAiFallbacks(modelId);

                var status = GetAiVocalModelStatus();
                SendEvent("aiModelStatus", status);
                MusicPlayerSendEvent("aiModelStatus", status);
                if (ok) SendAiVocalModeChanged();
            }
            catch (Exception ex)
            {
                var error = new
                {
                    modelId = modelId ?? "",
                    stage = "error",
                    percent = 0.0,
                    message = ex.Message
                };
                SendEvent("aiModelProgress", error);
                MusicPlayerSendEvent("aiModelProgress", error);
            }
        });

        return new { success = true, started = true };
    }

    private object DeleteAiVocalModel(JObject msg)
    {
        var modelId = msg["modelId"]?.ToString();
        if (AiVocalModelCatalog.Find(modelId) == null)
            return new { error = "Unknown AI vocal model" };

        bool deleted = AiVocalModelManager.Instance.Delete(modelId);
        var status = GetAiVocalModelStatus();
        SendEvent("aiModelStatus", status);
        MusicPlayerSendEvent("aiModelStatus", status);
        SendAiVocalModeChanged();
        return new { success = deleted, status };
    }

    private object SelectAiVocalModel(JObject msg)
    {
        var modelId = msg["modelId"]?.ToString();
        if (AiVocalModelCatalog.Find(modelId) == null)
            return new { error = "Unknown AI vocal model" };

        ConfigService.Instance.Update(c => c.AiVocalModelId = modelId!);
        KaraokeVersionService.Instance.ClearAiFallbacks(modelId);
        var status = GetAiVocalModelStatus();
        SendEvent("aiModelStatus", status);
        MusicPlayerSendEvent("aiModelStatus", status);
        SendAiVocalModeChanged();
        return status;
    }

    private async Task<object> GrabCookiesAsync(JObject msg)
    {
        var browser = msg["browser"]?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(browser)) return new { error = "No browser specified" };

        var (ok, cookies, error) = await YoutubeCookieService.GrabFromBrowserAsync(browser).ConfigureAwait(false);
        if (!ok || cookies.Count == 0)
            return new { error = error ?? "No cookies found" };

        ApplyCookies(cookies);
        return new { success = true, cookieCount = cookies.Count };
    }

    /// <summary>
    /// Quiet authentication used by the new launch experience. It never opens a
    /// browser/login window: it reuses saved cookies and, on desktop, may import
    /// them from the configured browser in the background. A phone with no saved
    /// session simply continues without blocking startup; the user can sign in
    /// later from Settings.
    /// </summary>
    private async Task<object> SilentAuthAsync()
    {
        try
        {
            var saved = YoutubeCookieService.LoadSaved();
            if (saved.Count > 0)
            {
                ApplyCookies(saved);
                return new { success = true, cookieCount = saved.Count, alreadySignedIn = true };
            }

            var cfg = ConfigService.Instance.Current;
            if (cfg?.AutoGrabCookies == true && SignInAsync == null &&
                !string.IsNullOrWhiteSpace(cfg.CookieBrowser))
            {
                var (ok, cookies, error) = await YoutubeCookieService
                    .GrabFromBrowserAsync(cfg.CookieBrowser)
                    .ConfigureAwait(false);

                if (ok && cookies.Count > 0)
                {
                    ApplyCookies(cookies);
                    return new { success = true, cookieCount = cookies.Count };
                }

                return new { success = false, skipped = true, error };
            }

            return new { success = false, skipped = true };
        }
        catch (Exception ex)
        {
            // Authentication must never block or break launch.
            return new { success = false, skipped = true, error = ex.Message };
        }
    }

    private object SubmitCookies(JObject msg)
    {
        var text = msg["text"]?.ToString() ?? "";
        var cookies = YoutubeCookieService.ParseCookies(text);
        if (cookies.Count == 0) return new { error = "No valid cookies found in the provided text" };
        ApplyCookies(cookies);
        return new { success = true, cookieCount = cookies.Count };
    }

    private void ApplyCookies(IReadOnlyList<System.Net.Cookie> cookies)
    {
        try
        {
            YoutubeCookieService.Save(cookies);
            _ytService.SetCookies(cookies);
        }
        catch { }
    }

    private object ClearAuthCookies()
    {
        try
        {
            YoutubeCookieService.Clear();
            _ytService.SetCookies(Array.Empty<System.Net.Cookie>());
            return new { success = true };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private object CompleteSetup(JObject msg)
    {
        try
        {
            var mode = StartupMode.SongRequests;
            if (msg.TryGetValue("startupMode", out var sm))
                Enum.TryParse<StartupMode>(sm.ToString(), true, out mode);

            // The user has now made the cookie decision (imported or skipped), so
            // automatic downloads may start from here on.
            try { _ytForm.SetupComplete = true; } catch { }

            // Remember the mode so the Settings selector reflects it and a runtime
            // switch starts from the same place next launch.
            try { ConfigService.Instance.Update(cfg => cfg.OperatingMode = mode.ToString()); } catch { }

            // Apply startup mode for the web UI
            if (_ytForm != null)
            {
                RunOnUi(() =>
                {
                    // Mobile shells choose their navigation from the mode before the
                    // mode itself opens its first window/tab.
                    try { _ytForm.NewUiRef?.SetOperatingMode(mode); } catch { }

                    switch (mode)
                    {
                        case StartupMode.MusicPlayer:
                            ShowMusicPlayer();
                            break;
                        case StartupMode.MusicShare:
                            ShowMusicPlayer();
                            _pendingMusicShareOpen = true;
                            break;
                        case StartupMode.Soundboard:
                            ShowSoundboard();
                            break;
                    }
                });
            }

            return new { success = true };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private async Task<object> StartUpdate(JObject msg)
    {
        try
        {
            if (!UpdateService.SelfUpdateSupported)
                return new { error = "This platform updates through the app store, not in-app." };

            if (LinuxPackaging.IsFlatpak)
                return new { error = "This Flatpak is updated with 'flatpak update' or your software center, not from inside the app." };

            var downloadUrl = msg["downloadUrl"]?.ToString();
            if (string.IsNullOrEmpty(downloadUrl))
                return new { error = "No download URL" };

            var packageInstaller = UpdateService.PackageInstaller;
            if (packageInstaller != null)
            {
                // Mobile: stay with the updater until the download has finished,
                // the APK has been verified and the system installer has opened.
                // Returning immediately let the startup flow continue while the
                // download was still running in the background.
                var progress = new Progress<UpdateService.UpdateProgress>(p =>
                    SendEvent("updateProgress", new { stage = p.Stage, progress = p.Percent, message = p.Message }));

                var error = await packageInstaller(downloadUrl, progress).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(error))
                {
                    SendEvent("updateProgress", new { stage = "error", progress = 0, message = error });
                    return new { error };
                }

                SendEvent("updateProgress", new { stage = "installing", progress = 100, message = "Installer opened. Complete the update there." });
                return new { success = true, completed = true, installKind = "package" };
            }

            // Desktop: the installer replaces the process and restarts it. Start it
            // in the background so the UI can stay on the update panel while the
            // process is torn down.
            _ = Task.Run(async () =>
            {
                try
                {
                    await UpdateInstaller.InstallAsync(downloadUrl, p =>
                        SendEvent("updateProgress", new { stage = p.Stage, progress = p.Percent, message = p.Message }));
                }
                catch (Exception ex)
                {
                    SendEvent("updateProgress", new { stage = "error", progress = 0, message = ex.Message });
                }
            });

            return new { success = true, started = true };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private async Task<object> CheckForUpdatesAsync(JObject? msg = null)
    {
        // Mobile hosts install updates through the store / a new APK: the release
        // assets are desktop archives, so offering them here would be wrong (and
        // the "Install Now" button would try to run the desktop installer).
        if (!UpdateService.SelfUpdateSupported)
        {
            return new
            {
                updateAvailable = false,
                selfUpdate = false,
                currentVersion = AppInfo.version,
                message = "Updates are installed with the app on this platform."
            };
        }

        try
        {
            // The startup prompt must not hold the intro hostage if GitHub is slow.
            var startup = msg?["startup"]?.ToObject<bool>() == true;
            var timeout = startup ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(15);

            var info = await UpdateService.CheckForUpdatesAsync(timeout).ConfigureAwait(false);
            return new
            {
                updateAvailable = info.UpdateAvailable,
                latestVersion = info.LatestVersion,
                currentVersion = info.CurrentVersion,
                downloadUrl = info.DownloadUrl,
                releaseNotes = info.ReleaseNotes,
                platform = info.Platform,
                assetName = info.AssetName,
                // How the update would be applied: the platform installer (the APK
                // on Android), a replaced AppImage, a Flatpak-managed update, or the
                // desktop's archive swap + relaunch.
                installKind = UpdateService.PackageInstaller != null
                    ? "package"
                    : info.InstallKind,
                flatpakId = LinuxPackaging.IsFlatpak ? LinuxPackaging.FlatpakId : null,
                error = info.Error
            };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }
}
