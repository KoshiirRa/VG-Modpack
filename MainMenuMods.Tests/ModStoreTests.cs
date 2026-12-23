using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Xunit;

namespace MainMenuMods.Tests
{
    public sealed class ModStoreTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "vg-mod-manager-" + Guid.NewGuid().ToString("N"));
        private readonly string _plugins;
        private readonly string _queue;
        private readonly ModStore _store;

        public ModStoreTests()
        {
            _plugins = Path.Combine(_root, "plugins");
            _queue = Path.Combine(_root, "config", "MainMenuMods", "pending-v1");
            Directory.CreateDirectory(_plugins);
            _store = new ModStore(_plugins, _queue);
        }

        [Fact]
        public void DisableWarning_AsksForABackup_AndForCustomOutpostsToEmptyRecyclerQueues()
        {
            var plain = new InstalledMod("Other.dll", new[] { new PluginMetadata("other", "Other", "1.0") }, true, false);
            var outposts = new InstalledMod("CustomOutposts.dll", new[] { new PluginMetadata(ModStore.CustomOutpostsGuid, "CustomOutposts", "0.1.0") }, true, false);
            var manager = new InstalledMod("MainMenuMods.dll", new[] { new PluginMetadata(ModStore.ManagerGuid, "Mods", "1.0") }, true, false);

            Assert.Contains("Back up", ModStore.DisableWarning(plain));
            Assert.DoesNotContain("Recycler", ModStore.DisableWarning(plain));
            Assert.Contains("Back up", ModStore.DisableWarning(outposts));
            Assert.Contains("Recycler", ModStore.DisableWarning(outposts));
            Assert.Equal("", ModStore.DisableWarning(manager));
        }

        [Fact]
        public void ScansPluginDeclarationsAndGroupsPluginsThatShareADll()
        {
            PutDll("third-party/Bundled.dll", "one", "two");
            PutDll("Library.dll");
            File.WriteAllText(Path.Combine(_plugins, "Native.dll"), "not a managed image");
            PutDll("Disabled.dll" + ModStore.DisabledSuffix, "offline");

            var rows = Scan();
            Assert.Equal(2, rows.Length);
            var bundle = Assert.Single(rows, row => row.Enabled);
            Assert.Equal("third-party/Bundled.dll", bundle.RelativePath);
            Assert.Equal(new[] { "one", "two" }, bundle.Plugins.Select(plugin => plugin.Guid));
            var disabled = Assert.Single(rows, row => !row.Enabled);
            Assert.Equal("Disabled.dll", disabled.RelativePath);
        }

        [Fact]
        public void DisablingAndEnablingPreservesTheDllAndItsNeighbors()
        {
            string source = PutDll("Test/Example.dll", "example");
            var bytes = File.ReadAllBytes(source);
            string config = Path.Combine(_plugins, "Test", "settings.json");
            File.WriteAllText(config, "{}");
            var before = Assert.Single(Scan());

            _store.Queue(before);
            Assert.True(File.Exists(source));
            Assert.False(Assert.Single(_store.ReadRequests()).Value.Enable);
            Apply();
            Assert.False(File.Exists(source));
            Assert.Equal(bytes, File.ReadAllBytes(source + ModStore.DisabledSuffix));
            Assert.Equal("{}", File.ReadAllText(config));
            Assert.Empty(_store.ReadRequests());

            var disabled = Assert.Single(Scan());
            Assert.False(disabled.Enabled);
            _store.Queue(disabled);
            Apply();
            Assert.Equal(bytes, File.ReadAllBytes(source));
            Assert.False(File.Exists(source + ModStore.DisabledSuffix));
            Assert.Empty(_store.ReadRequests());
        }

        [Fact]
        public void CancellingARequestLeavesThePluginEnabled()
        {
            string path = PutDll("Example.dll", "example");
            var mod = Assert.Single(Scan());
            _store.Queue(mod);
            _store.Cancel(mod.RelativePath);
            Apply();
            Assert.True(File.Exists(path));
            Assert.Empty(_store.ReadRequests());
        }

        [Fact]
        public void ReplacedDllFailsWithoutMovingItAndOtherRequestsCanProceed()
        {
            string source = PutDll("Example.dll", "example");
            string other = PutDll("Other.dll", "other");
            foreach (var row in Scan())
                _store.Queue(row);

            PutDll("Example.dll", "new-version");
            byte[] replacement = File.ReadAllBytes(source);
            _store.ApplyPending(_ => { });

            Assert.Equal(replacement, File.ReadAllBytes(source));
            Assert.False(File.Exists(source + ModStore.DisabledSuffix));
            Assert.False(File.Exists(other));
            Assert.Contains("changed", Assert.Single(_store.ReadRequests()).Value.Error);
        }

        [Fact]
        public void AFileNameCollisionKeepsBothFiles()
        {
            string source = PutDll("Example.dll", "example");
            _store.Queue(Assert.Single(Scan()));
            string occupied = PutDll("Example.dll" + ModStore.DisabledSuffix, "other");
            var bytes = File.ReadAllBytes(occupied);

            _store.ApplyPending(_ => { });

            Assert.True(File.Exists(source));
            Assert.Equal(bytes, File.ReadAllBytes(occupied));
            Assert.True(Assert.Single(Scan()).Conflict);
            Assert.Contains("occupied", Assert.Single(_store.ReadRequests()).Value.Error);
        }

        [Fact]
        public void RestartAfterACompletedRenameClearsTheRequest()
        {
            string source = PutDll("Example.dll", "example");
            _store.Queue(Assert.Single(Scan()));
            File.Move(source, source + ModStore.DisabledSuffix);

            Apply();

            Assert.Empty(_store.ReadRequests());
            Assert.False(Assert.Single(Scan()).Enabled);
        }

        [Fact]
        public void SelfDisableIsRejectedEvenWhenTheDllIsRenamed()
        {
            string path = PutDll("Renamed.dll", "other", ModStore.ManagerGuid);
            var row = Assert.Single(Scan());

            Assert.True(row.IsManager);
            Assert.Throws<IOException>(() => _store.Queue(row));
            Assert.True(File.Exists(path));
            Assert.Empty(_store.ReadRequests());
        }

        [Fact]
        public void DetectsTheBuiltManagersOwnPluginDeclaration()
        {
            File.Copy(typeof(ModStore).Assembly.Location, Path.Combine(_plugins, "MainMenuMods.dll"));
            var manager = Assert.Single(Scan());
            Assert.True(manager.IsManager);
            Assert.Equal("VG Mod Manager", Assert.Single(manager.Plugins).Name);
        }

        [Fact]
        public void EscapingThePluginsDirectoryIsRejected()
        {
            var invalid = new InstalledMod("../Outside.dll", Array.Empty<PluginMetadata>(), true, false);
            Assert.Throws<IOException>(() => _store.Queue(invalid));
        }

        [Fact]
        public void SymlinkedPluginsAreExcludedAndCannotBeQueued()
        {
            if (OperatingSystem.IsWindows())
                return; // Windows requires developer mode or elevated symlink permissions.

            var external = Path.Combine(_root, "other");
            Directory.CreateDirectory(external);
            Directory.CreateSymbolicLink(Path.Combine(_plugins, "Link"), external);
            PutDll("Link/External.dll", "external");
            var invalid = new InstalledMod("Link/External.dll", Array.Empty<PluginMetadata>(), true, false);

            Assert.Empty(Scan());
            Assert.Throws<IOException>(() => _store.Queue(invalid));
            Assert.True(File.Exists(Path.Combine(external, "External.dll")));
        }

        public void Dispose() => Directory.Delete(_root, true);

        private InstalledMod[] Scan() => _store.Scan(message => Assert.Fail(message));

        private void Apply() => new ModStore(_plugins, _queue).ApplyPending(message => Assert.Fail(message));

        private string PutDll(string relative, params string[] guids)
        {
            string path = Path.Combine(_plugins, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // Cecil 0.10.4 matches the loader's API. Start from an existing
            // module so fixture generation does not depend on its host detection.
            using var stream = new MemoryStream(File.ReadAllBytes(typeof(ModStoreTests).Assembly.Location));
            using var assembly = AssemblyDefinition.ReadAssembly(stream);
            var module = assembly.MainModule;
            var bepinex = module.AssemblyReferences.FirstOrDefault(reference => reference.Name == "BepInEx");
            if (bepinex == null)
            {
                bepinex = new AssemblyNameReference("BepInEx", new Version(5, 4, 0, 0));
                module.AssemblyReferences.Add(bepinex);
            }
            var attributeType = new TypeReference("BepInEx", "BepInPlugin", module, bepinex);
            var ctor = new MethodReference(".ctor", module.TypeSystem.Void, attributeType) { HasThis = true };
            for (int i = 0; i < 3; i++)
                ctor.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));

            foreach (var guid in guids)
            {
                var type = new TypeDefinition("Fixture", "Plugin" + module.Types.Count,
                    TypeAttributes.Public, module.TypeSystem.Object);
                var attribute = new CustomAttribute(ctor);
                attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, guid));
                attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, guid + " test plugin"));
                attribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, "1.0.0"));
                type.CustomAttributes.Add(attribute);
                module.Types.Add(type);
            }
            assembly.Write(path);
            return path;
        }
    }
}
