using System.Collections.Generic;

// The TV's color sampler keeps a crash marker in the Tizen preference store.
// These host tests compile the shipped service source unchanged, so they
// supply that one API. Nothing here ships to a TV.
namespace Tizen.Applications
{
    internal static class Preference
    {
        private static readonly Dictionary<string, object> Values = new Dictionary<string, object>();
        public static bool Contains(string key) { lock (Values) return Values.ContainsKey(key); }
        public static T Get<T>(string key) { lock (Values) return (T)Values[key]; }
        public static void Set(string key, object value) { lock (Values) Values[key] = value; }
        public static void Remove(string key) { lock (Values) Values.Remove(key); }
    }
}
