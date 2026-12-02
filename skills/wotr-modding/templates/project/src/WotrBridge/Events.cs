namespace WotrBridge
{
    /// <summary>
    /// Public hook for other mods (your content mod) to report what their content did.
    /// They call it through reflection, so they have no compile-time or load-time dependency on
    /// the bridge:
    ///
    ///   var t = System.Type.GetType("WotrBridge.Events, WotrBridge");
    ///   t?.GetMethod("Record")?.Invoke(null, new object[] { "scene_played", new { id = "..." } });
    ///
    /// Safe to call from any thread.
    /// </summary>
    public static class Events
    {
        public static void Record(string type, object data) => Main.EventLog.Record(type, data);
    }
}
