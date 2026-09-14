using System;
using System.IO;
using System.Reflection;

namespace TizenHueSync.Panel
{
    internal static class StartupDiagnostics
    {
        public static string Describe(Exception error, string stage, AssemblyName[] loaded)
        {
            // Exception messages and configuration contents can contain the
            // pairing key. Report only types, HRESULTs and known assembly names.
            while ((error is TypeInitializationException || error is TargetInvocationException)
                && error.InnerException != null) error = error.InnerException;
            string result = "Startup failed: " + stage + ".\n" + error.GetType().Name
                + " (0x" + error.HResult.ToString("X8") + ").";
            string file = (error as FileLoadException)?.FileName
                ?? (error as FileNotFoundException)?.FileName;
            AssemblyName requested = KnownAssembly(file);
            if (requested != null)
            {
                result += "\nNeeds " + requested.Name + " " + requested.Version + ".";
                foreach (var assembly in loaded)
                    if (assembly.Name == requested.Name)
                        return result + " Loaded: " + assembly.Version + ".";
                result += " Not loaded.";
            }
            return result;
        }

        private static AssemblyName KnownAssembly(string file)
        {
            if (string.IsNullOrEmpty(file) || file.IndexOfAny(new[] { '/', '\\', '\n', '\r' }) >= 0) return null;
            try
            {
                var name = new AssemblyName(file);
                // A fixed allowlist also keeps unexpected filenames or values
                // from being echoed out of an exception into the panel/log.
                if (name.Name == "Newtonsoft.Json" || name.Name == "TizenHueSync.Json" || name.Name == "BouncyCastle.Crypto"
                    || name.Name == "TizenHueSync.Core" || name.Name == "netstandard"
                    || name.Name == "System.Runtime" || name.Name == "System.Private.CoreLib"
                    || name.Name == "System.Runtime.Serialization.Primitives"
                    || name.Name == "System.Reflection.Emit.Lightweight"
                    || name.Name == "System.Reflection.Emit.ILGeneration"
                    || name.Name == "Tizen.Applications.Preference"
                    || name.Name == "Tizen.Applications.Common") return name;
            }
            catch (Exception) { }
            return null;
        }
    }
}
