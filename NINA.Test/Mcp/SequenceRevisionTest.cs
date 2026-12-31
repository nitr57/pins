// SPDX-License-Identifier: MPL-2.0

using Moq;
using NINA.Core.Enum;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Mcp.Adapter.Sequence;
using NINA.Mcp.Observatory;
using NINA.Profile.Interfaces;
using NINA.Sequencer;
using NINA.Sequencer.Conditions;
using NINA.Sequencer.Container;
using NINA.Sequencer.Interfaces.Mediator;
using NINA.Sequencer.SequenceItem.Utility;
using NINA.ViewModel.Sequencer;
using NUnit.Framework;

namespace NINA.Test.Mcp {

    /// <summary>A yes to a start only counts for the sequence the user was asked about.</summary>
    [TestFixture]
    public class SequenceRevisionTest {
        private readonly ISequencerFactory factory = Mock.Of<ISequencerFactory>();
        private readonly IProfileService profileService = Mock.Of<IProfileService>(p => p.ActiveProfile.SequenceSettings == Mock.Of<ISequenceSettings>());
        private Mock<ISequenceMediator> mediator = null!;
        private Mock<ISequence2VM> viewModel = null!;
        private Mock<ISequencer> sequencer = null!;
        private NinaSequenceService service = null!;
        private Annotation annotation = null!;
        private LoopCondition loop = null!;
        private SequentialContainer block = null!;
        private bool running;

        [SetUp]
        public void SetUp() {
            running = false;
            mediator = new Mock<ISequenceMediator>();
            mediator.Setup(m => m.StartAdvancedSequence(true)).Callback(() => running = true).Returns(new TaskCompletionSource().Task);
            sequencer = new Mock<ISequencer>();
            sequencer.SetupGet(s => s.MainContainer).Returns(Sequence());
            viewModel = new Mock<ISequence2VM>();
            viewModel.SetupGet(vm => vm.Sequencer).Returns(sequencer.Object);
            viewModel.SetupGet(vm => vm.SequencerFactory).Returns(factory);
            viewModel.SetupGet(vm => vm.IsRunning).Returns(() => running);
            var navigation = Mock.Of<ISequenceNavigationVM>(n => n.Initialized && n.Sequence2VM == viewModel.Object);
            var camera = new Mock<ICameraMediator>();
            camera.Setup(c => c.IsFreeToCapture(It.IsAny<ICameraConsumer>())).Returns(true);
            service = new NinaSequenceService(mediator.Object, navigation, Mock.Of<IProfileService>(), camera.Object, Mock.Of<IRotatorMediator>());
        }

        private SequenceRootContainer Sequence(string text = "M42") {
            annotation = new Annotation { Text = text };
            loop = new LoopCondition();
            block = new SequentialContainer { Name = "Block" };
            block.Add(annotation);
            block.Add(loop);
            var root = new SequenceRootContainer { Name = "Night" };
            root.Add(block);

            return root;
        }

        private Task<OperationResult> StartAsync(string? confirmed) {
            return service.StartSequenceAsync(skipValidation: true, service.StopCount, confirmed, CancellationToken.None);
        }

        private void AssertNotStarted(OperationResult result) {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Code, Is.EqualTo(ErrorCode.ConfirmationRequired), result.Message);
            mediator.Verify(m => m.StartAdvancedSequence(It.IsAny<bool>()), Times.Never);
        }

        [Test]
        public async Task UnchangedSequence_Starts() {
            string? confirmed = service.GetRevision();
            sequencer.Object.MainContainer.Validate();

            var result = await StartAsync(confirmed);

            Assert.That(confirmed, Is.Not.Empty);
            Assert.That(result.Success, Is.True, result.Message);
        }

        [Test]
        public async Task StartWithoutAConfirmedPlan_IsNotCompared() {
            Assert.That((await StartAsync(null)).Success, Is.True);
        }

        [Test]
        public async Task AnotherLoadedSequence_IsNotStarted() {
            string? confirmed = service.GetRevision();
            sequencer.SetupGet(s => s.MainContainer).Returns(Sequence("M31"));

            AssertNotStarted(await StartAsync(confirmed));
        }

        /// <summary>
        /// The user agreed for plan A. While the call waits, another client that already holds the edit lock puts plan B in place.
        /// </summary>
        [TestCase("clear")]
        [TestCase("load")]
        public async Task PlanReplacedWhileTheEditWaitsForTheLock_StaysUntouched(string edit) {
            string folder = System.IO.Path.Combine(TestContext.CurrentContext.WorkDirectory, System.IO.Path.GetRandomFileName());
            System.IO.Directory.CreateDirectory(folder);
            await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(folder, "C.json"), "{}");
            var profile = Mock.Of<IProfileService>(p => p.ActiveProfile.SequenceSettings.DefaultSequenceFolder == folder);
            var root = PlanWithTarget("A");
            sequencer.SetupGet(s => s.MainContainer).Returns(() => root);
            using var loadingB = new ManualResetEventSlim();
            using var finishB = new ManualResetEventSlim();
            // The first edit reads the sequencer under the lock; it stops there until the second one waits.
            var hold = false;
            viewModel.SetupGet(vm => vm.IsRunning).Returns(() => {
                if (hold) {
                    hold = false;
                    loadingB.Set();
                    finishB.Wait(TimeSpan.FromSeconds(30));
                    root = PlanWithTarget("B");
                }

                return false;
            });
            var navigation = Mock.Of<ISequenceNavigationVM>(n => n.Initialized && n.Sequence2VM == viewModel.Object);
            service = new NinaSequenceService(mediator.Object, navigation, profile, Mock.Of<ICameraMediator>(), Mock.Of<IRotatorMediator>());

            try {
                string? confirmed = service.GetRevision();
                hold = true;
                var first = Task.Run(() => service.LoadSequenceAsync("missing", null, CancellationToken.None));
                Assert.That(loadingB.Wait(TimeSpan.FromSeconds(30)), Is.True);

                var second = edit == "clear"
                    ? service.ClearTargetsAsync(confirmed, CancellationToken.None)
                    : service.LoadSequenceAsync("C", confirmed, CancellationToken.None);
                Assert.That(second.IsCompleted, Is.False, "it waits for the lock");
                finishB.Set();
                await first;
                var result = await second;

                Assert.That(result.Code, Is.EqualTo(ErrorCode.ConfirmationRequired), result.Message);
                Assert.That(((ISequenceContainer)root.Items[1]).Items.Select(item => item.Name), Is.EqualTo(new[] { "B" }));
                mediator.Verify(m => m.SetAdvancedSequence(It.IsAny<ISequenceRootContainer>()), Times.Never);

                var cleared = await service.ClearTargetsAsync(service.GetRevision(), CancellationToken.None);

                Assert.That(cleared.Success, Is.True, cleared.Message);
                Assert.That(((ISequenceContainer)root.Items[1]).Items, Is.Empty);
            } finally {
                finishB.Set();
                System.IO.Directory.Delete(folder, recursive: true);
            }
        }

        private static SequenceRootContainer PlanWithTarget(string name) {
            var targets = new TargetAreaContainer();
            targets.Add(new SequentialContainer { Name = name });
            var root = new SequenceRootContainer { Name = "Night" };
            root.Add(new StartAreaContainer());
            root.Add(targets);
            root.Add(new EndAreaContainer());

            return root;
        }

        /// <summary>As Touch-N-Stars does it: on the entities, without a call that MCP would see.</summary>
        [TestCase("value")]
        [TestCase("disable")]
        [TestCase("condition")]
        [TestCase("disable condition")]
        [TestCase("add")]
        [TestCase("remove")]
        public async Task EditWithinTheSequence_IsNotStarted(string edit) {
            string? confirmed = service.GetRevision();

            switch (edit) {
                case "value": annotation.Text = "M31"; break;
                case "disable": annotation.Status = SequenceEntityStatus.DISABLED; break;
                case "condition": loop.CompletedIterations = 1; break;
                case "disable condition": loop.Status = SequenceEntityStatus.DISABLED; break;
                case "add": block.Add(new Annotation { Text = "more" }); break;
                case "remove": block.Remove(annotation); break;
            }

            AssertNotStarted(await StartAsync(confirmed));
        }

        [Test]
        public void FoldingInTheEditor_IsNoChange() {
            string? before = service.GetRevision();
            block.IsExpanded = !block.IsExpanded;

            Assert.That(service.GetRevision(), Is.EqualTo(before));
        }

        [Test]
        public async Task LinkedTemplate_CountsWithItsContent_ButNotWhetherItIsLoaded() {
            var reference = new TemplateReference {
                SourceKind = TemplateReferenceSourceKind.User, RelativePath = "Lum.template.json", DisplayName = "Lum"
            };
            var resolver = new TemplateLinkResolver();
            var linked = new LinkedTemplateContainer(resolver) { TemplateReference = reference.Clone() };
            block.Add(linked);
            Library("before");

            string? confirmed = service.GetRevision();
            Assert.That(linked.IsMaterialized, Is.False, "reading the revision loads nothing into the sequence");
            linked.TryResolveTemplate();
            Assert.That(service.GetRevision(), Is.EqualTo(confirmed));

            Library("after");

            AssertNotStarted(await StartAsync(confirmed));

            void Library(string text) {
                var content = new SequentialContainer { Name = "Lum" };
                content.Add(new Annotation { Text = text });
                resolver.UpdateTemplates([new TemplatedSequenceContainer(profileService, "User", content, reference.Clone(), null)], true, null);
            }
        }

        [Test]
        public async Task BeforeTheSequencerIsReady_ThereIsNoRevision() {
            sequencer.SetupGet(s => s.MainContainer).Returns((ISequenceRootContainer)null!);

            Assert.That(service.GetRevision(), Is.Null);
            Assert.That((await StartAsync(null)).Success, Is.False);
        }
    }
}
