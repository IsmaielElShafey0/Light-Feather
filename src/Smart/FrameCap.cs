using System;
using System.IO;

namespace LightFeather
{
    /// <summary>
    /// For a game too fast for free sharpening (<see cref="SharpenGuard"/>), holds it at 1.5 times the screen's refresh
    /// rate with the NVIDIA driver's own frame rate limiter ("Max Frame Rate"), set in the game's driver profile. The
    /// sharpened picture shows one frame per screen refresh, so a game far above that rate draws frames nobody sees,
    /// and Windows' capture and the filter then take their share from it. Held at 1.5 times the rate, every refresh
    /// still gets a new frame to sharpen and the game keeps room on the card: ULTRAKILL ran 248 fps with a 1% low of
    /// 237 to 238 with sharpening and without, the sharpened picture at 165 fps with no refresh missed (crisp.md, round
    /// twelve). At twice the rate its 1% low fell 7 to 9% with sharpening; at the refresh rate itself the driver's cap
    /// drifts against the screen and the sharpened picture missed about four refreshes a second. The driver reads the
    /// profile when the game starts, so the cap applies from the game's next launch. It stays between boosts until the
    /// user turns sharpening, the crisp picture or Smart Boost off. A cap the user set, for the game or for every game,
    /// is left alone. A game no NVIDIA profile runs gets one of its own, named "Light Feather: game.exe", which goes
    /// again with the cap. NVIDIA graphics only; no admin rights needed.
    /// </summary>
    internal static class FrameCap
    {
        /// <summary>FRL_FPS in NVIDIA's NvApiDriverSettings.h: the Control Panel's "Max Frame Rate".</summary>
        public const uint LimiterId = 0x10835002;
        const string Prefix = "Light Feather: ";

        static string ExeName(GameRecord record) { return Path.GetFileName(record.Exe); }

        /// <summary>The cap for a screen's refresh rate: 1.5 times it, rounded; 0 when the rate is unknown.</summary>
        public static int For(int refreshHz) { return refreshHz < 30 ? 0 : Math.Min(1000, (refreshHz * 3 + 1) / 2); }

        /// <summary>The game started after Light Feather's cap was set, so the driver holds it at the cap now.</summary>
        /// <param name="created">The game process's creation time, as a UTC FILETIME.</param>
        public static bool InPlace(GameRecord record, long created)
        {
            return record != null && record.FrameCap > 0 && created > 0 && record.FrameCapSet < created;
        }

        /// <summary>Caps the game at 1.5 times <paramref name="refreshHz"/> from its next launch. The record is saved before the driver is changed.</summary>
        public static void Set(GameRecord record, GameBook book, int refreshHz, Action<string> log)
        {
            int hz = For(refreshHz);
            if (hz == 0 || record.FrameCap == hz || !GameLaunch.CanSet(record.Exe) || !Nvapi.Available) return;
            string exe = ExeName(record);
            var now = Nvapi.ReadProfileSetting(exe, LimiterId);
            if (now.Status != Nvapi.OK && now.Status != Nvapi.SETTING_NOT_FOUND && now.Status != Nvapi.EXECUTABLE_NOT_FOUND)
            {
                log("Could not read " + record.Title + "'s NVIDIA settings (NvAPI " + now.Status + ").");
                return;
            }
            bool ours = record.FrameCap > 0 && now.Status == Nvapi.OK && now.Own && now.Value == record.FrameCap;
            if (record.FrameCap > 0 && !ours) return;   // changed or taken away by hand since: left as the user has it
            if (!ours && now.Status == Nvapi.OK && now.Value != 0)
            {
                log(record.Title + " already has a frame rate cap of " + now.Value + " fps in the NVIDIA settings"
                    + (now.Own ? "" : " for every game") + "; left as it is.");
                return;
            }

            int oldCap = record.FrameCap;
            long oldSet = record.FrameCapSet;
            string oldProfile = record.FrameCapProfile;
            // The name of a profile that may be made is recorded first too, so it can always be found and taken away.
            record.FrameCap = hz;
            record.FrameCapSet = DateTime.UtcNow.ToFileTimeUtc();
            if (now.Status == Nvapi.EXECUTABLE_NOT_FOUND) record.FrameCapProfile = Prefix + exe;
            if (!book.Save())
            {
                record.FrameCap = oldCap;
                record.FrameCapSet = oldSet;
                record.FrameCapProfile = oldProfile;
                return;
            }
            bool made;
            int rc = Nvapi.WriteProfileSetting(exe, LimiterId, (uint)hz, now.Status == Nvapi.EXECUTABLE_NOT_FOUND ? Prefix + exe : null, out made);
            if (rc != Nvapi.OK)
            {
                record.FrameCap = oldCap;
                record.FrameCapSet = oldSet;
                record.FrameCapProfile = made ? Prefix + exe : oldProfile;
                book.Save();
                log("Could not set a frame rate cap for " + record.Title + " in the NVIDIA settings (NvAPI " + rc + ").");
                return;
            }
            if (!made && now.Status != Nvapi.EXECUTABLE_NOT_FOUND) record.FrameCapProfile = oldProfile;
            book.Save();
            log(record.Title + " is held at " + hz + " fps, 1.5 times the screen's refresh rate, from its next launch while sharpening is on"
                + (made ? " (in a new NVIDIA profile for it)" : now.Profile != null ? " (in its NVIDIA profile, " + now.Profile + ")" : "")
                + ": every refresh still gets a new frame, and sharpening then costs the game no frames.");
        }

        /// <summary>Takes the cap away again, if it is still the one Light Feather set; a profile Light Feather made goes too.</summary>
        public static void Remove(GameRecord record, GameBook book, Action<string> log)
        {
            if (record.FrameCap == 0 && record.FrameCapProfile == null) return;
            string exe = ExeName(record);
            int rc = Nvapi.OK;
            if (Nvapi.Available)
            {
                var now = Nvapi.ReadProfileSetting(exe, LimiterId);
                if (record.FrameCapProfile != null && now.Profile == record.FrameCapProfile)
                    rc = Nvapi.DeleteProfile(record.FrameCapProfile, exe);
                else if (record.FrameCap > 0 && now.Status == Nvapi.OK && now.Own && now.Value == record.FrameCap)
                    rc = Nvapi.RemoveProfileSetting(exe, LimiterId);
                // Otherwise it was changed or taken away by hand, or the profile is gone: nothing of Light Feather's is left.
            }
            if (rc != Nvapi.OK && rc != Nvapi.EXECUTABLE_NOT_FOUND && rc != Nvapi.PROFILE_NOT_FOUND)
            {
                log("Could not take away " + record.Title + "'s frame rate cap in the NVIDIA settings (NvAPI " + rc + ").");
                return;
            }
            bool had = record.FrameCap > 0;
            record.FrameCap = 0;
            record.FrameCapSet = 0;
            record.FrameCapProfile = null;
            book.Save();
            if (had) log(record.Title + " is no longer held at 1.5 times the screen's refresh rate.");
        }

        /// <summary>One line for the dry run and the dev test, read-only.</summary>
        public static string Describe(string exePath, int refreshHz)
        {
            int hz = For(refreshHz);
            if (hz == 0) return "screen refresh rate unknown: no frame rate cap";
            if (!Nvapi.Available) return "no NVIDIA driver: no frame rate cap with sharpening";
            if (!GameLaunch.CanSet(exePath)) return "exe name too common for a driver profile: no frame rate cap";
            string exe = Path.GetFileName(exePath);
            var now = Nvapi.ReadProfileSetting(exe, LimiterId);
            if (now.Status == Nvapi.EXECUTABLE_NOT_FOUND)
                return "no NVIDIA profile runs " + exe + ": if it runs faster than " + hz + " fps with sharpening on, one is made to hold it there from its next launch";
            if (now.Status != Nvapi.OK && now.Status != Nvapi.SETTING_NOT_FOUND) return "NVIDIA settings unreadable (NvAPI " + now.Status + ")";
            string where = "NVIDIA profile " + (now.Profile ?? "?");
            if (now.Status == Nvapi.OK && now.Value != 0)
                return where + ": frame rate cap " + now.Value + " fps" + (now.Own ? " (its own)" : " (for every game)");
            return where + ": no frame rate cap; if it runs faster than " + hz + " fps with sharpening on, it is held there from its next launch";
        }
    }
}
