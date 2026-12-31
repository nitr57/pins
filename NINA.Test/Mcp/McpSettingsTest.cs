// SPDX-License-Identifier: MPL-2.0

using NINA.Core.Utility;
using NINA.Mcp;
using NINA.Mcp.Adapter;
using NINA.Mcp.Tools;
using NINA.Mcp.Transport;
using NUnit.Framework;

namespace NINA.Test.Mcp {

    [TestFixture]
    public class McpSettingsTest {
        private readonly Dictionary<string, string> variables = [];
        private string folder;
        private string file;

        [SetUp]
        public void SetUp() {
            variables.Clear();
            folder = Directory.CreateTempSubdirectory("mcp-settings-").FullName;
            file = Path.Combine(folder, "sub", "mcp-settings.json");
        }

        [TearDown]
        public void TearDown() {
            Directory.Delete(folder, recursive: true);
        }

        private McpSettings Open() {
            return new McpSettings(file, name => variables.GetValueOrDefault(name));
        }

        /// <summary>Boxes set up with the variables before there were settings must not notice them.</summary>
        [Test]
        public void WithoutAFile_TheVariablesMeanWhatTheyAlwaysMeant(
            [Values("", "0", "1", "maybe")] string enabled,
            [Values("", "0", "true", " ", "maybe")] string readOnly,
            [Values("", " secret ")] string token) {
            variables["PINS_MCP_ENABLED"] = enabled;
            variables["PINS_MCP_READONLY"] = readOnly;
            variables["PINS_MCP_TOKEN"] = token;

            var options = McpServerOptions.FromEnvironment("1", name => variables.GetValueOrDefault(name));
            var state = Open().Current;

            Assert.That((state.Enabled, !state.Control, state.HasToken), Is.EqualTo((options.Enabled, options.ReadOnly, options.BearerToken != null)));
            Assert.That(McpBearerToken.IsAuthorized(state.TokenHash, $"Bearer {options.BearerToken}"), Is.True);
            Assert.That(File.Exists(file), Is.False);
        }

        [Test]
        public void NewToken_AllowsOnlyReading_UntilControlIsAllowed_AndSurvivesARestart() {
            var settings = Open();
            string token = settings.CreateToken();

            Assert.That(settings.Current.Control, Is.False);

            settings.Set(enabled: null, control: true);

            var state = Open().Current;

            Assert.That((state.Enabled, state.Control, state.HasToken), Is.EqualTo((true, true, true)));
            Assert.That(state.TokenCreated, Is.Not.Null);
            Assert.That(McpBearerToken.IsAuthorized(state.TokenHash, "Bearer " + token), Is.True);
            Assert.That(McpBearerToken.IsAuthorized(state.TokenHash, "Bearer other"), Is.False);
            Assert.That(File.ReadAllText(file), Does.Not.Contain(token));

            if (!OperatingSystem.IsWindows()) {
                Assert.That(File.GetUnixFileMode(file), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            }
        }

        [Test]
        public void Control_NeedsAToken_AndEndsWithIt() {
            var settings = Open();

            Assert.Throws<InvalidOperationException>(() => settings.Set(null, control: true));

            string first = settings.CreateToken();
            settings.Set(null, control: true);
            string second = settings.CreateToken();

            Assert.That(settings.Current.Control, Is.True, "a renewed token keeps the rights");
            Assert.That(McpBearerToken.IsAuthorized(settings.Current.TokenHash, "Bearer " + first), Is.False);
            Assert.That(second, Is.Not.EqualTo(first));

            Assert.That(settings.RemoveToken().Control, Is.False);

            settings.CreateToken();

            Assert.That(settings.Current.Control, Is.False, "a later token does not bring the right back");
        }

        [Test]
        public void Variables_WinOverTheFile_AndCannotBeChanged() {
            var settings = Open();
            settings.CreateToken();
            settings.Set(enabled: false, control: true);

            variables["PINS_MCP_ENABLED"] = "1";
            variables["PINS_MCP_READONLY"] = "1";
            variables["PINS_MCP_TOKEN"] = "fixed";
            settings = Open();

            var state = settings.Current;

            Assert.That((state.Enabled, state.Control, state.TokenCreated), Is.EqualTo((true, false, (DateTimeOffset?)null)));
            Assert.That((state.EnabledFromEnvironment, state.ControlFromEnvironment, state.TokenFromEnvironment), Is.EqualTo((true, true, true)));
            Assert.That(McpBearerToken.IsAuthorized(state.TokenHash, "Bearer fixed"), Is.True);
            Assert.Throws<InvalidOperationException>(() => settings.Set(enabled: false, null));
            Assert.Throws<InvalidOperationException>(() => settings.Set(null, control: true));
            Assert.Throws<InvalidOperationException>(() => settings.CreateToken());
            Assert.Throws<InvalidOperationException>(() => settings.RemoveToken());
        }

        [TestCase("")]
        [TestCase("{")]
        [TestCase("null")]
        [TestCase("{\"TokenHash\":\"xyz\"}")]
        [TestCase("{\"TokenHash\":\"abcd\"}")]
        public void BrokenFile_KeepsTheServerOff_UntilTheSettingsAreSaved(string content) {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, content);

            var settings = Open();

            Assert.That((settings.Current.Enabled, settings.Current.Control, settings.Current.Broken), Is.EqualTo((false, false, true)));
            Assert.That(settings.Set(enabled: true, null).Enabled, Is.True);
            Assert.That(Open().Current.Broken, Is.False);
        }

        [Test]
        public void FailedSave_ChangesNothing() {
            File.WriteAllText(Path.Combine(folder, "sub"), "a file where the folder should be");

            var settings = Open();

            Assert.Throws(Is.InstanceOf<IOException>(), () => settings.CreateToken());
            Assert.That(settings.Current.HasToken, Is.False);
        }

        /// <summary>What voids a user's yes to an open question: any change, also one that was taken back.</summary>
        [Test]
        public void Access_IsAnotherObject_OnlyAfterAChange() {
            var settings = Open();
            settings.CreateToken();
            settings.Set(null, control: true);
            var access = new McpSettingsAccess(settings);
            var before = access.Current;

            Assert.That(access.Current, Is.SameAs(before));

            settings.Set(null, control: false);
            Assert.That(access.Current.ReadOnly, Is.True);

            settings.Set(null, control: true);
            Assert.That(access.Current.ReadOnly, Is.False);
            Assert.That(access.Current, Is.Not.SameAs(before));
        }

        /// <summary>A client must not change its own rights: nothing in the tool catalog knows the settings.</summary>
        [Test]
        public void NoTool_ReachesTheSettings() {
            var references = typeof(McpTool).Assembly.GetReferencedAssemblies().Select(assembly => assembly.Name);

            Assert.That(references, Has.None.StartsWith("NINA"), "NINA.Mcp holds every tool and knows no NINA type");
        }
    }
}
