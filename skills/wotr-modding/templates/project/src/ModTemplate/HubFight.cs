using System.Collections.Generic;
using System;
using System.Linq;
using Kingmaker;
using Kingmaker.EntitySystem;
using UnityEngine;

namespace ModTemplate
{
    /// <summary>
    /// Fights inside a hub. Hubs (the crusade's camps and capitals) are peaceful zones
    /// (RuntimeAreaSettings.Peaceful): UnitMemoryController skips noticing enemies there, so hostiles stand still
    /// and combat never starts. While any unit whose blueprint has "hub_fight": true in content (ids.json) is
    /// alive in the loaded area, this lifts the flag; once they're down (or the area changes) it puts back
    /// exactly what it took. The flag is runtime-only (rebuilt on load, not saved), so a save made mid-fight
    /// can't leave the hub unpeaceful. Summon such units only when their fight starts.
    /// </summary>
    internal sealed class HubFight : MonoBehaviour
    {
        static HubFight _instance;
        static HashSet<string> _fightGuids;

        static HashSet<string> FightGuids => _fightGuids ?? (_fightGuids = new HashSet<string>(
            Main.Ids.Extra.Where(kv => (bool?)kv.Value["hub_fight"] == true).Select(kv => (string)kv.Value["guid"])));

        public static void Ensure()
        {
            if (_instance != null || FightGuids.Count == 0) return;
            var go = new GameObject(Main.Name + ".HubFight");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<HubFight>();
        }

        AreaPersistentState _area;
        int _released;
        float _next;

        void Update()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1f;
            try
            {
                if (!Game.HasInstance) return;
                var state = Game.Instance.State?.LoadedAreaState;
                if (state != _area)
                {
                    // New area state: its settings were built fresh, nothing of ours to give back.
                    if (_released > 0) Log.Info("hub fight: area changed, dropping " + _released + " held peaceful releases");
                    _area = state; _released = 0;
                }
                if (state == null || Kingmaker.EntitySystem.Persistence.LoadingProcess.Instance.IsLoadingInProcess) return;

                var guids = FightGuids;
                bool fighting = Game.Instance.State.Units.Any(u => u.IsInGame && !u.Descriptor.State.IsDead
                                                                    && guids.Contains(u.Blueprint.AssetGuid.ToString()));
                var peaceful = state.Settings.Peaceful;
                if (fighting && _released == 0 && peaceful.Count > 0)
                {
                    _released = peaceful.Count;
                    for (int i = 0; i < _released; i++) peaceful.Release();
                    Log.Info("hub fight: lifted peaceful zone (count " + _released + ") in " + Game.Instance.CurrentlyLoadedArea?.name);
                    DevEvents.Record("peaceful_lifted", new { count = _released });
                }
                else if (!fighting && _released > 0)
                {
                    for (int i = 0; i < _released; i++) peaceful.Retain();
                    Log.Info("hub fight: restored peaceful zone (count " + peaceful.Count + ")");
                    DevEvents.Record("peaceful_restored", new { count = peaceful.Count });
                    _released = 0;
                }
            }
            catch (Exception e)
            {
                Log.Error(e, "hub fight");
                _next = Time.unscaledTime + 30f;   // don't spam the log
            }
        }
    }
}
