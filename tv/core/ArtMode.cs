namespace TizenHueSync.Core
{
    /// <summary>
    /// The TV owner chooses the source. A paired client cannot enable it or
    /// override the TV's own observation. Only this choice is persisted.
    /// </summary>
    public static class ArtMode
    {
        public const string KeepSyncing = "sync", Tv = "tv", External = "external";
        public static bool IsValid(string choice)
        { return choice == KeepSyncing || choice == Tv || choice == External; }

        public static string Label(string choice)
        { return choice == Tv ? "Pause on TV" : choice == External ? "Pause via API" : "Keep syncing"; }
    }
}
