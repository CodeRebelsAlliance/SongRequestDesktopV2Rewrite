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
    private object GetFullConfig()
    {
        var cfg = ConfigService.Instance.Current;
        if (cfg == null) return new { };
        return new
        {            address = cfg.Address ?? "",
            fetchingTimer = cfg.FetchingTimer,
            threads = cfg.Threads,
            autoEnqueue = cfg.AutoEnqueue,
            requestUrl = cfg.RequestUrl ?? "",
            presentationFullscreen = cfg.PresentationFullscreen,
            normalizeVolume = cfg.NormalizeVolume,
            equalizer = CamelCase(cfg.Equalizer),
            useCaptionLyricsFallback = cfg.UseCaptionLyricsFallback,            enableAnnouncements = cfg.EnableAnnouncements,
            bearerToken = cfg.BearerToken ?? "",
            defaultSorting = cfg.DefaultSorting ?? "",
            defaultSubmitMethod = cfg.DefaultSubmitMethod ?? "search",
            libraryScanFolders = cfg.LibraryScanFolders ?? new List<string>(),
            libraryAllowedExtensions = cfg.LibraryAllowedExtensions ?? new List<string>(),
            libraryAutoScanOnStartup = cfg.LibraryAutoScanOnStartup,
            libraryAutoAddDownloads = cfg.LibraryAutoAddDownloads,
            operatingMode = cfg.OperatingMode ?? "SongRequests",
            presentationZoom = Math.Clamp(cfg.PresentationZoom, 0.5, 2.0),
            libraryRemoveMissingOnScan = cfg.LibraryRemoveMissingOnScan,
            libraryRecommendationsEnabled = cfg.LibraryRecommendationsEnabled,
            autoplayEnabled = cfg.AutoplayEnabled,
            lyricsFontScale = (double)cfg.LyricsFontScale,
            lyricsHidden = cfg.LyricsHidden,
            audioSampleRate = cfg.AudioSampleRate,
            audioOutputDeviceNumber = cfg.AudioOutputDeviceNumber,
            metadataProviderMusicBrainz = cfg.MetadataProviderMusicBrainz,
            metadataProviderITunes = cfg.MetadataProviderITunes,
            metadataProviderDeezer = cfg.MetadataProviderDeezer,
            metadataProviderCoverArtArchive = cfg.MetadataProviderCoverArtArchive,
            metadataProviderAcoustId = cfg.MetadataProviderAcoustId,
            acoustIdApiKey = cfg.AcoustIdApiKey ?? "",
            metadataProviderDiscogs = cfg.MetadataProviderDiscogs,
            discogsToken = cfg.DiscogsToken ?? "",
            metadataProviderPriority = cfg.MetadataProviderPriority ?? new List<string>(),
            logPlayback = cfg.LogPlayback,
            useNewUI = cfg.UseNewUI,
            autoStart = cfg.AutoStart,
            startMinimized = cfg.StartMinimized,
            minimizeToTray = cfg.MinimizeToTray,
            closeToTray = cfg.CloseToTray,
            traySupported = TrayIconFactory.IsSupported,
            autoStartSupported = AutoStart.IsSupported,
            // Mobile hosts: hide the desktop-only settings (tray, autostart, tool
            // downloads, in-app updates) instead of offering dead options.
            isMobile = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS(),
            selfUpdateSupported = UpdateService.SelfUpdateSupported,
            globalKeyboardShortcuts = cfg.GlobalKeyboardShortcuts,
            globalShortcutsSupported = RemoteControlService.Instance.GlobalShortcutsSupported,
            registeredGlobalShortcuts = RemoteControlService.Instance.RegisteredGlobalShortcuts,
            toolPromptDismissed = cfg.ToolPromptDismissed,
            cookieBrowser = cfg.CookieBrowser ?? string.Empty,
            autoGrabCookies = cfg.AutoGrabCookies,
            newLaunchExperience = cfg.NewLaunchExperience,
            systemMediaIntegration = cfg.SystemMediaIntegration,
            listenTogetherEnabled = cfg.ListenTogetherEnabled,
            listenTogetherQualityKbps = cfg.ListenTogetherQualityKbps,
            autoAnalyzeSongs = cfg.AutoAnalyzeSongs,
            autoAnalyzeLibraryOnAdd = cfg.AutoAnalyzeLibraryOnAdd,
            autoAnalyzeLibraryOnAlgorithmUpdate = cfg.AutoAnalyzeLibraryOnAlgorithmUpdate,
            karaokeMode = cfg.KaraokeMode,
            playKaraokeVersions = cfg.PlayKaraokeVersions,
            enhancedVocalRemoval = cfg.EnhancedVocalRemoval,
            aiVocalModelId = cfg.AiVocalModelId,
            aiDisclaimerAccepted = cfg.AiDisclaimerAccepted,
            systemMediaSupported = MediaSessionFactory.IsSupported,
            systemMediaBackend = MediaSessionFactory.SupportedBackendName,
            systemMediaActive = SystemMediaActive,
            apiEnabled = cfg.ApiEnabled,
            apiBindAddress = cfg.ApiBindAddress,
            apiPort = cfg.ApiPort,
            apiToken = cfg.ApiToken,
            mcpEnabled = cfg.McpEnabled,
            mcpBindAddress = cfg.McpBindAddress,
            mcpPort = cfg.McpPort,
            mcpToken = cfg.McpToken,
            integrationStatus = Integration.AppIntegrationServer.Instance.GetStatusObject()
        };
    }

    private object GetRemoteConfig()
    {
        var cfg = ConfigService.Instance.Current;
        if (cfg == null) return new { };
        var remote = RemoteControlConfiguration.Ensure(cfg.RemoteControl);

        // Keybinds keyed by action id (matches the web UI action ids)
        var keybinds = new Dictionary<string, object>
        {
            ["PlayPause"] = KeybindData(remote.PlayPauseKeybind),
            ["SkipNext"] = KeybindData(remote.SkipNextKeybind),
            ["Previous"] = KeybindData(remote.PreviousKeybind),
            ["Stop"] = KeybindData(remote.StopKeybind),
            ["VolumeUp"] = KeybindData(remote.VolumeUpKeybind),
            ["VolumeDown"] = KeybindData(remote.VolumeDownKeybind),
            ["CrossfadeUp"] = KeybindData(remote.CrossfadeUpKeybind),
            ["CrossfadeDown"] = KeybindData(remote.CrossfadeDownKeybind),
            ["Announcement"] = KeybindData(remote.AnnouncementKeybind),
            ["AnnouncementPlaySoundToggle"] = KeybindData(remote.AnnouncementPlaySoundToggleKeybind),
            ["AnnouncementPushToTalkToggle"] = KeybindData(remote.AnnouncementPushToTalkToggleKeybind),
            ["AnnouncementDimDbUp"] = KeybindData(remote.AnnouncementDimDbUpKeybind),
            ["AnnouncementDimDbDown"] = KeybindData(remote.AnnouncementDimDbDownKeybind)
        };

        var midis = new Dictionary<string, object?>
        {
            ["PlayPause"] = MidiData(remote.PlayPauseMidi),
            ["SkipNext"] = MidiData(remote.SkipNextMidi),
            ["Previous"] = MidiData(remote.PreviousMidi),
            ["Stop"] = MidiData(remote.StopMidi),
            ["Volume"] = MidiData(remote.VolumeMidi),
            ["Crossfade"] = MidiData(remote.CrossfadeMidi),
            ["Announcement"] = MidiData(remote.AnnouncementMidi),
            ["AnnouncementPlaySoundToggle"] = MidiData(remote.AnnouncementPlaySoundToggleMidi),
            ["AnnouncementPushToTalkToggle"] = MidiData(remote.AnnouncementPushToTalkToggleMidi),
            ["AnnouncementDimDb"] = MidiData(remote.AnnouncementDimDbMidi)
        };

        return new
        {
            midiEnabled = remote.MidiEnabled,
            midiInputDevice = remote.MidiInputDevice,
            midiOutputDevice = remote.MidiOutputDevice,
            inputs = GetMidiInputDeviceList(),
            outputs = GetMidiOutputDeviceList(),
            keybinds,
            midis
        };
    }

    private static object KeybindData(KeyboardShortcutConfig? k) => new
    {
        enabled = k?.Enabled == true && !string.IsNullOrWhiteSpace(k.Gesture),
        gesture = k?.Gesture ?? string.Empty
    };

    private static object? MidiData(MidiMapping? m)
    {
        if (m == null || !m.IsConfigured) return null;
        return new
        {
            channel = m.Channel,
            note = m.Note,
            messageType = m.MessageType,
            velocityPressed = m.VelocityPressed,
            velocityUnpressed = m.VelocityUnpressed
        };
    }

    private List<object> GetMidiInputDeviceList() =>
        RemoteControlService.Instance.MidiService.GetInputDevices()
            .Select(d => (object)new { number = d.DeviceNumber, name = d.Name })
            .ToList();

    private List<object> GetMidiOutputDeviceList() =>
        RemoteControlService.Instance.MidiService.GetOutputDevices()
            .Select(d => (object)new { number = d.DeviceNumber, name = d.Name })
            .ToList();

    private object ReloadConfig()
    {
        try
        {
            ConfigService.Instance.Reload();
            RemoteControlService.Instance.ApplyConfig();
            try { Integration.AppIntegrationServer.Instance.ApplyConfig(); } catch { }
            return new { success = true };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private object SaveRemoteConfig(JObject msg)
    {
        try
        {
            ConfigService.Instance.Update(cfg =>
            {
                var remote = RemoteControlConfiguration.Ensure(cfg.RemoteControl);

                if (msg.TryGetValue("midiEnabled", out var me)) remote.MidiEnabled = me.ToObject<bool>();
                if (msg.TryGetValue("midiInputDevice", out var mi)) remote.MidiInputDevice = mi.ToObject<int>();
                if (msg.TryGetValue("midiOutputDevice", out var mo)) remote.MidiOutputDevice = mo.ToObject<int>();

                if (msg["keybinds"] is JObject kb)
                {
                    ApplyKeybind(kb, "PlayPause", remote.PlayPauseKeybind);
                    ApplyKeybind(kb, "SkipNext", remote.SkipNextKeybind);
                    ApplyKeybind(kb, "Previous", remote.PreviousKeybind);
                    ApplyKeybind(kb, "Stop", remote.StopKeybind);
                    ApplyKeybind(kb, "VolumeUp", remote.VolumeUpKeybind);
                    ApplyKeybind(kb, "VolumeDown", remote.VolumeDownKeybind);
                    ApplyKeybind(kb, "CrossfadeUp", remote.CrossfadeUpKeybind);
                    ApplyKeybind(kb, "CrossfadeDown", remote.CrossfadeDownKeybind);
                    ApplyKeybind(kb, "Announcement", remote.AnnouncementKeybind);
                    ApplyKeybind(kb, "AnnouncementPlaySoundToggle", remote.AnnouncementPlaySoundToggleKeybind);
                    ApplyKeybind(kb, "AnnouncementPushToTalkToggle", remote.AnnouncementPushToTalkToggleKeybind);
                    ApplyKeybind(kb, "AnnouncementDimDbUp", remote.AnnouncementDimDbUpKeybind);
                    ApplyKeybind(kb, "AnnouncementDimDbDown", remote.AnnouncementDimDbDownKeybind);
                }

                if (msg["midis"] is JObject midi)
                {
                    ApplyMidi(midi, "PlayPause", m => remote.PlayPauseMidi = m);
                    ApplyMidi(midi, "SkipNext", m => remote.SkipNextMidi = m);
                    ApplyMidi(midi, "Previous", m => remote.PreviousMidi = m);
                    ApplyMidi(midi, "Stop", m => remote.StopMidi = m);
                    ApplyMidi(midi, "Volume", m => remote.VolumeMidi = m);
                    ApplyMidi(midi, "Crossfade", m => remote.CrossfadeMidi = m);
                    ApplyMidi(midi, "Announcement", m => remote.AnnouncementMidi = m);
                    ApplyMidi(midi, "AnnouncementPlaySoundToggle", m => remote.AnnouncementPlaySoundToggleMidi = m);
                    ApplyMidi(midi, "AnnouncementPushToTalkToggle", m => remote.AnnouncementPushToTalkToggleMidi = m);
                    ApplyMidi(midi, "AnnouncementDimDb", m => remote.AnnouncementDimDbMidi = m);
                }
            });

            RemoteControlService.Instance.ApplyConfig();
            return new { success = true };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private static void ApplyKeybind(JObject keybinds, string action, KeyboardShortcutConfig target)
    {
        if (keybinds[action] is not JObject o) return;
        target.Gesture = o["gesture"]?.ToString() ?? string.Empty;
        target.Enabled = (o["enabled"]?.ToObject<bool>() ?? false) && !string.IsNullOrWhiteSpace(target.Gesture);
    }

    private static void ApplyMidi(JObject midis, string action, Action<MidiMapping?> setter)
    {
        if (!midis.ContainsKey(action)) return;
        if (midis[action] is not JObject o)
        {
            setter(null);
            return;
        }
        setter(new MidiMapping
        {
            Channel = o["channel"]?.ToObject<int>() ?? 1,
            Note = o["note"]?.ToObject<int>() ?? 0,
            MessageType = o["messageType"]?.ToString() ?? "NoteOn",
            VelocityPressed = o["velocityPressed"]?.ToObject<int>() ?? 127,
            VelocityUnpressed = o["velocityUnpressed"]?.ToObject<int>() ?? 0
        });
    }

    private object ApplyMidiDevices(JObject msg)
    {
        try
        {
            var enabled = msg["enabled"]?.ToObject<bool>() ?? false;
            var input = msg["inputDevice"]?.ToObject<int>() ?? -1;
            var output = msg["outputDevice"]?.ToObject<int>() ?? -1;
            RemoteControlService.Instance.ApplyMidiDevices(input, output, enabled);
            return new { success = true };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private object TestMidiFeedback()
    {
        try
        {
            var svc = RemoteControlService.Instance.MidiService;
            if (!svc.IsEnabled || svc.OutputDeviceNumber == null)
                return new { error = "Please enable MIDI and select an output device first." };

            for (int note = 0; note < 128; note++) svc.SendNoteOn(1, note, 64);
            _ = Task.Delay(500).ContinueWith(_ =>
            {
                for (int note = 0; note < 128; note++) svc.SendNoteOff(1, note);
            });
            return new { success = true };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private object StartMidiCapture()
    {
        try
        {
            var svc = RemoteControlService.Instance.MidiService;
            lock (_midiCaptureLock)
            {
                if (!_midiCaptureSubscribed)
                {
                    svc.MidiMessageReceived += OnMidiCaptureMessage;
                    _midiCaptureSubscribed = true;
                }
            }
            return new { success = true };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private object StopMidiCapture()
    {
        try
        {
            UnsubscribeMidiCapture();
            return new { success = true };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private void UnsubscribeMidiCapture()
    {
        try
        {
            var svc = RemoteControlService.Instance.MidiService;
            lock (_midiCaptureLock)
            {
                if (!_midiCaptureSubscribed) return;
                svc.MidiMessageReceived -= OnMidiCaptureMessage;
                _midiCaptureSubscribed = false;
            }
        }
        catch { }
    }

    private void OnMidiCaptureMessage(object? sender, MidiMessage message)
    {
        var parsed = MidiEventParser.Parse(message);
        if (parsed != null) SendEvent("midiInput", parsed);
    }
}
