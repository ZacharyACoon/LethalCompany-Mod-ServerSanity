using System.Collections.Generic;
using System.Linq;
using Dissonance.Audio.Playback;
using UnityEngine;

namespace ServerSanity
{
    /// <summary>
    /// Ends the sounds that are playing right now, for when one is stuck. Only in this player's own game, hosting or not:
    /// each player's game plays its own sounds, and there is nothing to send a vanilla game to end them all.
    ///
    /// Not ended:
    /// - Voices.
    /// - Background loops. The game starts most of them only once, so they would stay silent. They are started again where
    ///   they were, which does end other sounds played on top by the same source.
    /// Anything can play again afterwards: nothing is muted. What the game itself keeps starting comes right back.
    /// </summary>
    internal static class StopSounds
    {
        public static bool InGame => StartOfRound.Instance != null;

        public static void Stop()
        {
            if (!InGame) return;
            HashSet<AudioSource> background = AreaBackground();
            var ended = new List<string>();
            foreach (AudioSource sound in Object.FindObjectsOfType<AudioSource>())
            {
                if (!sound.isPlaying || sound.GetComponent<VoicePlayback>() != null) continue;
                if (sound.loop && sound.clip != null && (background.Contains(sound) || StartsByItself(sound)))
                {
                    int at = sound.timeSamples;
                    sound.Stop();
                    sound.Play();
                    sound.timeSamples = at;
                    continue;
                }
                ended.Add(sound.clip != null ? $"{sound.name} ({sound.clip.name})" : sound.name);
                sound.Stop();
            }
            // Tells which sound was stuck, if it happens again.
            Mod.Log.LogInfo($"Stopped {ended.Count} sounds: {string.Join(", ", ended)}.");
        }

        /// <summary>
        /// Loops that play from the moment their object exists: rain, waterfalls, machines, an enemy's breathing. Items
        /// don't count, because some only become a loop when grabbed or used, except the apparatus in its socket.
        /// </summary>
        private static bool StartsByItself(AudioSource sound)
        {
            if (!sound.playOnAwake) return false;
            GrabbableObject item = sound.GetComponentInParent<GrabbableObject>();
            return item == null || item is LungProp { isLungDocked: true };
        }

        /// <summary>The background that the game's code starts: wind on moons, what changes when entering an area, and the company's wall.</summary>
        private static HashSet<AudioSource> AreaBackground()
        {
            var sources = new HashSet<AudioSource>();
            foreach (HighAndLowAltitudeAudio wind in Object.FindObjectsOfType<HighAndLowAltitudeAudio>())
                sources.UnionWith(new[] { wind.HighAudio, wind.LowAudio, wind.NightAudio });
            foreach (AudioReverbTrigger area in Object.FindObjectsOfType<AudioReverbTrigger>(true))
                if (area.audioChanges != null) sources.UnionWith(area.audioChanges.Where(c => c != null).Select(c => c.audio));
            foreach (DepositItemsDesk desk in Object.FindObjectsOfType<DepositItemsDesk>())
                sources.Add(desk.constantWallAudio);
            return sources;
        }
    }
}
