using System;
using System.Collections.Generic;

namespace LightFeather
{
    internal sealed class CuratedService
    {
        public readonly string Name;
        public readonly string Note;
        public CuratedService(string name, string note) { Name = name; Note = note; }
    }

    /// <summary>Built-in knowledge: what counts as gaming-related, and which Windows services are safe to pause.</summary>
    internal static class Defaults
    {
        /// <summary>Never closed, whatever the settings say.</summary>
        public static readonly HashSet<string> NeverTouch = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "lightfeather.exe",
            "msmpeng.exe", "nissrv.exe", "mpdefendercoreservice.exe",
            "securityhealthservice.exe", "securityhealthsystray.exe", "smartscreen.exe",
        };

        /// <summary>Launchers, overlays, voice chat, anti-cheat and tuning tools kept by default.</summary>
        public static readonly HashSet<string> GamingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // launchers
            "steam.exe", "steamwebhelper.exe", "steamservice.exe", "gameoverlayui.exe", "gameoverlayui64.exe",
            "epicgameslauncher.exe", "epicwebhelper.exe", "eosoverlayrenderer-win64-shipping.exe",
            "battle.net.exe",
            "riotclientservices.exe", "riotclientux.exe", "riotclientuxrender.exe", "riotclientcrashhandler.exe",
            "eadesktop.exe", "eabackgroundservice.exe", "ealauncher.exe", "origin.exe",
            "upc.exe", "ubisoftconnect.exe", "ubisoftgamelauncher.exe", "uplaywebcore.exe",
            "galaxyclient.exe", "galaxyclient helper.exe", "galaxyclientservice.exe", "galaxycommunication.exe",
            "rockstarservice.exe", "socialclubhelper.exe",
            "playnite.desktopapp.exe", "playnite.fullscreenapp.exe",
            // Xbox
            "xboxpcapp.exe", "xboxapp.exe", "xboxpcappft.exe", "gamingservices.exe", "gamingservicesnet.exe",
            "gamebar.exe", "gamebarftserver.exe", "gamebarpresencewriter.exe", "gameinputsvc.exe",
            // voice
            "discord.exe",
            // anti-cheat
            "vgtray.exe", "vgc.exe", "easyanticheat.exe", "easyanticheat_eos.exe", "beservice.exe",
            "faceit.exe", "faceitservice.exe", "faceitclient.exe",
            // monitoring, capture, tuning
            "msiafterburner.exe", "rtss.exe", "rtsshooksloader64.exe", "encoderserver.exe", "encoderserver64.exe",
            "hwinfo64.exe", "obs64.exe", "ghelper.exe", "fancontrol.exe", "throttlestop.exe",
            // controllers and audio routing
            "ds4windows.exe", "dsx.exe", "joytokey.exe", "antimicrox.exe",
            "betterjoyforcemu.exe", "betterjoy.exe", "x360ce.exe", "xoutput.exe", "joyshockmapper.exe",
            "voicemeeter.exe", "voicemeeterpro.exe", "voicemeeter8.exe", "voicemeeter8x64.exe",
        };

        /// <summary>
        /// Emulator frontends (the detector's list) and Minecraft launchers, kept like the launchers above: the player
        /// returns to them, and a store game a frontend starts through Steam does not have it in its launch chain. What
        /// they start (games, emulators, Minecraft clients) is no helper of theirs: one running in the background is
        /// judged on its own (ProcessScanner.KeptAncestor).
        /// </summary>
        public static readonly HashSet<string> FrontendNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "launchbox.exe", "bigbox.exe", "es-de.exe", "emulationstation.exe", "retrobat.exe", "emulatorlauncher.exe",
            "pegasus-fe.exe", "attract.exe", "attractplus.exe", "parallel-launcher.exe", "retrofe.exe", "shadps4qtlauncher.exe",
            "pinupmenu.exe", "pinbally.exe", "pinballx.exe", "hyperspin.exe", "rocketlauncher.exe",
            "minecraftlauncher.exe", "prismlauncher.exe", "modrinth app.exe",
        };

        /// <summary>
        /// The embedded browsers frontends show their pages in (Modrinth App: WebView2; LaunchBox: CefSharp): part of the
        /// app, which breaks without them.
        /// </summary>
        public static readonly HashSet<string> FrontendWebViews = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "msedgewebview2.exe", "cefsharp.browsersubprocess.exe",
        };

        /// <summary>Lower-case path fragments: game libraries, GPU and audio drivers, peripherals, laptop control software.</summary>
        public static readonly string[] GamingPaths =
        {
            // game libraries
            @"\steamapps\", @"\steam\", @"\epic games\", @"\riot games\", @"\riot vanguard\", @"\xboxgames\",
            @"\gog galaxy\", @"\gog games\", @"\ubisoft\", @"\origin games\", @"\ea games\", @"\electronic arts\",
            @"\battle.net\", @"\blizzard", @"\rockstar games\", @"\games\", @"\easyanticheat", @"\battleye\",
            @"\ea\", @"\faceit", @"\anticheatexpert", @"\microsoft.xbox", @"\microsoft.gaming", @"\discord\",
            // graphics and audio
            @"\nvidia", @"\amd\", @"\ati technologies\", @"\realtek\", @"\nahimic", @"\dolby", @"\dts\", @"\waves\",
            // gaming network adapters
            @"\rivetnetworks", @"\killer",
            // peripherals
            @"\lghub\", @"\logitech", @"\razer", @"\steelseries\", @"\corsair\", @"\hyperx", @"\wooting",
            @"\roccat", @"\elgato\",
            // laptop and motherboard control (fans, performance modes, hotkeys)
            @"\asus\", @"\armoury", @"\msi\", @"\alienware", @"\omen", @"\acer\", @"\predatorsense",
            @"\nitrosense", @"\legion", @"\synaptics", @"\elan",
        };

        public static bool IsGaming(string name, string path)
        {
            if (GamingNames.Contains(name) || FrontendNames.Contains(name)) return true;
            string lower = path.ToLowerInvariant();
            foreach (var fragment in GamingPaths)
                if (lower.IndexOf(fragment, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        /// <summary>
        /// Windows and updater services that games do not need. A name ending in * is a prefix;
        /// any other name also matches its per-user instances (Name_1a2b3).
        /// </summary>
        public static readonly CuratedService[] Services =
        {
            // SysMain is not here on purpose: it also runs memory compression, and stopping it did not
            // help games in any measurement found (notes/smart-boost/research/memory-storage-io.md).
            new CuratedService("WSearch", "Search indexing"),
            new CuratedService("DiagTrack", "Telemetry"),
            new CuratedService("dmwappushservice", "Telemetry routing"),
            new CuratedService("Spooler", "Printing"),
            new CuratedService("wuauserv", "Windows Update"),
            new CuratedService("UsoSvc", "Windows Update scheduling"),
            new CuratedService("BITS", "Background downloads"),
            new CuratedService("DoSvc", "Update sharing (Delivery Optimization)"),
            new CuratedService("WerSvc", "Error reporting"),
            new CuratedService("PcaSvc", "Program compatibility assistant"),
            new CuratedService("DPS", "Diagnostics"),
            new CuratedService("WdiServiceHost", "Diagnostics host"),
            new CuratedService("WdiSystemHost", "Diagnostics host"),
            new CuratedService("MapsBroker", "Offline maps"),
            new CuratedService("lfsvc", "Location"),
            new CuratedService("Fax", "Fax"),
            new CuratedService("stisvc", "Scanners and cameras"),
            new CuratedService("PhoneSvc", "Phone link"),
            new CuratedService("RetailDemo", "Retail demo"),
            new CuratedService("wisvc", "Windows Insider"),
            new CuratedService("WMPNetworkSvc", "Media sharing"),
            new CuratedService("RemoteRegistry", "Remote registry"),
            new CuratedService("TrkWks", "Shortcut link tracking"),
            new CuratedService("WalletService", "Wallet"),
            new CuratedService("OneSyncSvc", "Mail, contacts and calendar sync"),
            new CuratedService("PimIndexMaintenanceSvc", "Contact indexing"),
            new CuratedService("UnistoreSvc", "Contact and calendar storage"),
            new CuratedService("UserDataSvc", "Contact and calendar access"),
            new CuratedService("MessagingService", "Text messaging"),
            new CuratedService("ClickToRunSvc", "Office updates"),
            new CuratedService("edgeupdate", "Edge updates"),
            new CuratedService("edgeupdatem", "Edge updates"),
            new CuratedService("MicrosoftEdgeElevationService", "Edge helper"),
            new CuratedService("gupdate", "Google updates"),
            new CuratedService("gupdatem", "Google updates"),
            new CuratedService("GoogleUpdater*", "Google updates"),
            new CuratedService("GoogleChromeElevationService", "Chrome helper"),
            new CuratedService("AdobeARMservice", "Adobe updates"),
            new CuratedService("MozillaMaintenance", "Firefox updates"),
        };

        /// <summary>
        /// Services that are never stopped, even when ticked on the Services tab: audio, controllers,
        /// Xbox and Game Pass, Windows' own repair and install services, laptop fan and performance
        /// control, and the drivers that keep games on the right cores. Anti-cheat is handled by
        /// <see cref="GameKnowledge.IsAntiCheatService"/>. A name ending in * is a prefix.
        /// </summary>
        static readonly string[] NeverStopServices =
        {
            "Audiosrv", "AudioEndpointBuilder", "GameInputSvc", "XblAuthManager", "XblGameSave", "XboxNetApiSvc",
            "XboxGipSvc", "GamingServices", "GamingServicesNet", "TrustedInstaller", "WaaSMedicSvc", "BcastDVRUserService*",
            "amd3dvcache*", "AMDPPM*", "esifsvc", "ipfsvc", "DptfPolicy*", "DellTechHub", "OCControl.Service*", "AWCC*",
            "ASUSOptimization", "ArmouryCrateControlInterface", "ArmouryCrateService", "AsHidService", "ImControllerService",
            "LenovoVantageService", "LITSSVC", "HPOmenCap*", "OmenCommandCenter*", "NVDisplay.ContainerLocalSystem",
            "NvContainerLocalSystem", "nvagent", "AMD External Events Utility", "RtkAudioUniversalService", "NahimicService",
            "WbioSrvc", "NgcSvc", "NgcCtnrSvc", "VaultSvc", "KeyIso", "SamSs", "SCardSvr", "BDESVC",
        };

        public static bool NeverStop(string name)
        {
            foreach (var entry in NeverStopServices)
            {
                if (entry.EndsWith("*", StringComparison.Ordinal)
                    ? name.StartsWith(entry.Substring(0, entry.Length - 1), StringComparison.OrdinalIgnoreCase)
                    : string.Equals(name, entry, StringComparison.OrdinalIgnoreCase) || name.StartsWith(entry + "_", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static CuratedService FindService(string name)
        {
            foreach (var s in Services)
            {
                if (s.Name.EndsWith("*", StringComparison.Ordinal))
                {
                    if (name.StartsWith(s.Name.Substring(0, s.Name.Length - 1), StringComparison.OrdinalIgnoreCase)) return s;
                }
                else if (string.Equals(name, s.Name, StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith(s.Name + "_", StringComparison.OrdinalIgnoreCase))
                {
                    return s;
                }
            }
            return null;
        }
    }
}
