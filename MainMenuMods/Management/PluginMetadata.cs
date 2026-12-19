using System;
using System.IO;
using System.Linq;
using Mono.Cecil;

namespace MainMenuMods
{
    internal sealed class PluginMetadata
    {
        public string Guid { get; }
        public string Name { get; }
        public string Version { get; }

        public PluginMetadata(string guid, string name, string version)
        {
            Guid = guid;
            Name = name;
            Version = version;
        }

        public static PluginMetadata[] Read(string path)
        {
            // Read metadata only. A skip or a load exception can still leave a
            // perfectly readable BepInPlugin declaration on disk.
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var assembly = AssemblyDefinition.ReadAssembly(stream);
                return assembly.MainModule.GetTypes()
                    .Where(type => !type.IsAbstract && !type.IsInterface && type.HasCustomAttributes)
                    .SelectMany(type => type.CustomAttributes)
                    .Where(attribute => attribute.AttributeType.FullName == "BepInEx.BepInPlugin" &&
                        attribute.AttributeType.Scope.Name == "BepInEx" && attribute.ConstructorArguments.Count == 3)
                    .Select(attribute => new PluginMetadata(
                        attribute.ConstructorArguments[0].Value as string,
                        attribute.ConstructorArguments[1].Value as string,
                        attribute.ConstructorArguments[2].Value as string))
                    .Where(plugin => !string.IsNullOrWhiteSpace(plugin.Guid) && !string.IsNullOrWhiteSpace(plugin.Name))
                    .ToArray();
            }
            catch (BadImageFormatException)
            {
                return Array.Empty<PluginMetadata>();
            }
        }
    }
}
