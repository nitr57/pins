// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.DependencyInjection;
using Moq;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Mcp;
using NINA.Mcp.Adapter;
using NINA.Mcp.Observatory;
using NINA.Mcp.Resources;
using NINA.Mcp.Tools;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.Container;
using NINA.Sequencer.Interfaces.Mediator;
using NINA.Sequencer.SequenceItem;
using NINA.Sequencer.Trigger;
using NINA.WPF.Base.Interfaces.Mediator;
using NUnit.Framework;
using System.ComponentModel.Composition;
using System.Reflection;

namespace NINA.Test.Mcp {

    /// <summary>
    /// Keeps <see cref="McpCoverage"/> complete: every function of pins has an entry that says which MCP tool or resource
    /// offers it, or why none does. After adding a function (or merging one from N.I.N.A.), add its line there.
    /// </summary>
    [TestFixture]
    public class McpCoverageTest {

        /// <summary>The interfaces through which pins is operated.</summary>
        private static readonly Type[] Operations = [
            typeof(ICameraMediator), typeof(ITelescopeMediator), typeof(IFocuserMediator), typeof(IFilterWheelMediator),
            typeof(IGuiderMediator), typeof(IRotatorMediator), typeof(IFlatDeviceMediator), typeof(IDomeMediator),
            typeof(ISwitchMediator), typeof(IWeatherDataMediator), typeof(ISafetyMonitorMediator), typeof(IImagingMediator),
            typeof(IImageSaveMediator), typeof(IApplicationMediator), typeof(IApplicationStatusMediator), typeof(IGuideCameraMediator),
            typeof(ISequenceMediator), typeof(IAdvancedGuider), typeof(IGuidingCoach), typeof(IGuideIncidentRecorder), typeof(IIndiAccess)
        ];

        private static readonly Type[] SequenceParts = [
            typeof(ISequenceItem), typeof(ISequenceTrigger), typeof(ISequenceCondition), typeof(ISequenceContainer)
        ];

        private static ServiceProvider Server() {
            return new ServiceCollection()
                .AddSingleton(Mock.Of<IPinsObservatory>())
                .AddPinsMcp(new McpServerOptions())
                .BuildServiceProvider();
        }

        /// <summary>"ICameraMediator.CoolCamera" for a method, "Sequence.TakeExposure" for an instruction, trigger, condition or container.</summary>
        private static IEnumerable<string> Functions() {
            var methods = Operations
                .Append(typeof(IDeviceMediator<,,>))
                .SelectMany(type => type.GetMethods().Where(method => !method.IsSpecialName).Select(method => $"{type.Name.Split('`')[0]}.{method.Name}"));

            // The parts NINA offers in the sequencer are the exported ones.
            var parts = typeof(ISequenceItem).Assembly.GetTypes()
                .Where(type => type.GetCustomAttributes<ExportAttribute>().Any(export => SequenceParts.Contains(export.ContractType)))
                .Select(type => $"Sequence.{type.Name}");

            return methods.Concat(parts).Distinct();
        }

        [Test]
        public void EveryFunctionOfPins_HasAnEntry() {
            Assert.That(
                Functions().Except(McpCoverage.Table.Keys).Order(),
                Is.Empty,
                "New in pins: say in McpCoverage which MCP tool or resource offers it, or why none does.");
        }

        [Test]
        public void EveryEntry_IsStillAFunctionOfPins() {
            Assert.That(McpCoverage.Table.Keys.Except(Functions()).Order(), Is.Empty, "No longer in pins: remove the entry from McpCoverage.");
        }

        [Test]
        public void EveryEntry_NamesAnExistingToolOrResource_OrAReason() {
            using var server = Server();

            var tools = server.GetServices<McpTool>().Select(tool => tool.Name).ToHashSet();
            var resources = server.GetServices<McpResource>().Select(resource => resource.Uri).ToHashSet();

            Assert.Multiple(() => {
                foreach (var (function, entry) in McpCoverage.Table) {
                    var fits = entry.Kind switch {
                        McpCoverage.Kind.Tool => tools.Contains(entry.Text),
                        McpCoverage.Kind.Resource => resources.Contains(entry.Text),
                        _ => entry.Text.Length >= 10
                    };

                    Assert.That(fits, Is.True, $"{function}: {entry}");
                }
            });
        }
    }
}
