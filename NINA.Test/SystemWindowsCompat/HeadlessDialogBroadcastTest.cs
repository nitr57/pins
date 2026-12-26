#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using Microsoft.AspNetCore.SignalR;
using Moq;
using NINA.Core.Model;
using NINA.Core.SignalR;
using NINA.Core.Utility;
using NINA.Core.Utility.WindowService;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using NINA.PlateSolving;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.Interfaces;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.ViewModel;
using NINA.WPF.Base.ViewModel;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace NINA.Test.SystemWindowsCompat {

    /// <summary>
    /// What the headless WindowService broadcasts to Touch-N-Stars after a dialog opened, and which dialog a button click
    /// from Touch-N-Stars reaches. DialogBroadcaster.Instance is static: the fixture leaves its capturing broadcaster set.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class HeadlessDialogBroadcastTest {
        private readonly List<DialogData> sent = [];
        private readonly List<string> messages = [];
        private Action<string> onSend;

        [SetUp]
        public void SetUp() {
            DialogService.CloseAllDialogs();
            lock (sent) {
                sent.Clear();
                messages.Clear();
            }

            onSend = null;

            var proxy = new Mock<IClientProxy>();
            proxy.Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object[]>(), It.IsAny<CancellationToken>()))
                .Callback<string, object[], CancellationToken>((method, args, _) => {
                    lock (sent) {
                        if (args[0] is DialogData data) {
                            sent.Add(data);
                            messages.Add($"{method} {data.Title}");
                        } else {
                            messages.Add($"{method} {args[0]}");
                        }
                    }

                    onSend?.Invoke(args[0] is DialogData dialog ? $"{method} {dialog.Title}" : method);
                })
                .Returns(Task.CompletedTask);
            var clients = new Mock<IHubClients>();
            clients.Setup(c => c.All).Returns(proxy.Object);
            var hub = new Mock<IHubContext<DialogHub>>();
            hub.Setup(h => h.Clients).Returns(clients.Object);
            _ = new DialogBroadcaster(hub.Object);
        }

        [TearDown]
        public void TearDown() {
            DialogService.CloseAllDialogs();
        }

        public sealed class ValueVM : BaseINPC {
            private int value = 1;

            public int Value {
                get => value;
                set {
                    this.value = value;
                    RaisePropertyChanged();
                }
            }

            public ICommand OKCommand { get; } = new RelayCommand(_ => { });

            public ICommand CancelCommand { get; } = new RelayCommand(_ => { });
        }

        [Test]
        public async Task AnUpdate_SendsTheCurrentValues_AndTheDialogsButtons() {
            var vm = new ValueVM();
            _ = new WindowService().ShowDialog(vm, "Values");
            await WaitUntilAsync(() => Sent().Count >= 1, "the dialog is broadcast");

            vm.Value = 2;
            await WaitUntilAsync(() => Sent().Count >= 2, "the update is broadcast");

            var update = Sent().Last();
            Assert.That(update.Parameters["Value"], Is.EqualTo("2"), "not the value from when the dialog opened");
            Assert.That(update.AvailableCommands, Is.EqualTo(new[] { "OK", "Cancel" }), "not a bare Cancel");
        }

        [Test]
        public async Task ThePlateSolveHistory_IsBroadcastOncePerChange_AlsoWhenTheStatusIsShownAgain() {
            // Center keeps one status VM for all its runs
            var status = new PlateSolvingStatusVM();
            var first = new WindowService();
            _ = first.ShowDialog(status, "Center");
            await first.Close();
            _ = new WindowService().ShowDialog(status, "Center");
            await Task.Delay(300);
            int before = Sent().Count;

            status.PlateSolveHistory.Add(new PlateSolveResult());
            await Task.Delay(500);

            Assert.That(Sent().Count - before, Is.EqualTo(1));
        }

        [Test]
        public async Task ThePlateSolveStatus_SendsTheMeasurements() {
            // WindowService recognises the status VM by its type name and reads the history entries by property name
            var status = new PlateSolvingStatusVM();
            _ = new WindowService().ShowDialog(status, "Center");
            await WaitUntilAsync(() => Sent().Count >= 1, "the dialog is broadcast");

            var solveTime = new DateTime(2026, 11, 10, 22, 15, 30);

            status.PlateSolveHistory.Add(new PlateSolveResult(solveTime) { Success = false, PositionAngle = 12.346 });
            await WaitUntilAsync(() => Sent().Any(data => data.SlewAndCenter?.Measurements?.Count == 1), "the measurement is broadcast");

            var measurement = Sent().Last(data => data.SlewAndCenter?.Measurements?.Count == 1).SlewAndCenter.Measurements.Single();

            Assert.That(measurement.Time, Is.EqualTo(solveTime.ToString("HH:mm:ss")), "formatted as WindowService does");
            Assert.That(measurement.Success, Is.False);
            Assert.That(measurement.Rotation, Is.EqualTo("12.35"));
            Assert.That(measurement.ErrorDistance, Is.EqualTo("--"), "no separation yet");
        }

        [Test]
        public async Task TheMeridianFlip_SendsItsStepsAndACancelButton() {
            // WindowService recognises the flip VM by its type name and reads Steps, ActiveStep and each step by name
            var flip = new MeridianFlipVM(
                Mock.Of<IProfileService>(),
                Mock.Of<ITelescopeMediator>(),
                Mock.Of<IGuiderMediator>(),
                Mock.Of<IImagingMediator>(),
                Mock.Of<IDomeMediator>(),
                Mock.Of<IDomeFollower>(),
                Mock.Of<IApplicationStatusMediator>(),
                Mock.Of<IFilterWheelMediator>(),
                Mock.Of<IImageHistoryVM>(),
                Mock.Of<IAutoFocusVMFactory>());
            var passMeridian = new WorkflowStep("PassMeridian", "Pass meridian", () => Task.FromResult(true)) { Finished = true };
            var doFlip = new WorkflowStep("Flip", "Flip", () => Task.FromResult(true));

            flip.Steps = new AutomatedWorkflow { passMeridian, doFlip };
            flip.Steps.ActiveStep = doFlip;

            // As MeridianFlipVM.MeridianFlip shows it
            _ = new WindowService().ShowDialog(flip, "Meridian flip", ResizeMode.NoResize, WindowStyle.None, flip.CancelCommand);
            await WaitUntilAsync(() => Sent().Any(data => data.MeridianFlip?.StepCount == 2), "the flip dialog is broadcast");

            var data = Sent().Last(data => data.MeridianFlip?.StepCount == 2);

            Assert.That(data.MeridianFlip.Steps.Select(step => (step.Id, step.Title, step.Finished, step.IsCurrent)), Is.EqualTo(new[] {
                ("PassMeridian", "Pass meridian", true, false),
                ("Flip", "Flip", false, true)
            }));
            Assert.That(data.AvailableCommands, Is.EqualTo(new[] { "Cancel" }));
        }

        [Test]
        public void AClick_ReachesTheNewestDialogOfItsContentType() {
            var clicked = new List<string>();
            int older = DialogService.RegisterDialog(new DialogService.DialogInfo { Title = "older", ContentType = "Type" });
            DialogService.AddButton(older, "OK", "OK", onClick: () => clicked.Add("older"));
            int newer = DialogService.RegisterDialog(new DialogService.DialogInfo { Title = "newer", ContentType = "Type" });
            DialogService.AddButton(newer, "OK", "OK", onClick: () => clicked.Add("newer"));

            Assert.That(new DialogHub().ClickDialogButton("Type", "OK").Result, Is.True);

            Assert.That(clicked, Is.EqualTo(new[] { "newer" }));
        }

        [Test]
        public void AClick_WithoutAMatchingDialogOrButton_ReportsFailure() {
            int id = DialogService.RegisterDialog(new DialogService.DialogInfo { Title = "t", ContentType = "Type" });
            DialogService.AddButton(id, "OK", "OK", onClick: () => { });

            Assert.That(new DialogHub().ClickDialogButton("Other", "OK").Result, Is.False);
            Assert.That(new DialogHub().ClickDialogButton("Type", "Apply").Result, Is.False);
        }

        [Test]
        public async Task ADialogOpenedWhileThePreviousOneCloses_StaysVisible() {
            // The close starts its clear after the result callback: a second dialog that is shown and broadcast in the
            // callback is always ahead of the first one's clear, as happened by chance with two message boxes in a row
            var second = new WindowService();
            int first = DialogService.RegisterDialog(new DialogService.DialogInfo {
                Title = "first",
                ContentType = typeof(ValueVM).FullName,
                ResultCallback = _ => {
                    second.ShowDialog(new ValueVM(), "second");
                    Assert.That(SpinWait.SpinUntil(() => ActiveTitle() == "second", 5000), Is.True, "the second dialog is broadcast");
                }
            });

            DialogService.CloseDialog(first);
            await Task.Delay(300);

            Assert.That(ActiveTitle(), Is.EqualTo("second"), "an app that connects now is shown the second dialog");
            Assert.That(Messages().Last(), Is.EqualTo("ReceiveDialog second"), "no clear follows it");

            await second.Close();
            await WaitUntilAsync(() => Messages().Last() == ClearMessage, "the second dialog is cleared by its own close");
            Assert.That(ActiveTitle(), Is.Null);
        }

        [Test]
        public async Task ADialogWaitingToBeSent_IsNotSuppressedByTheClearOfThePreviousOne() {
            // Another dialog's send holds the broadcast lock, the second dialog queues behind it, and then the first one's
            // clear arrives
            var release = new ManualResetEventSlim();
            var blocked = new ManualResetEventSlim();
            onSend = message => {
                if (message == "ReceiveDialog blocker") {
                    blocked.Set();
                    release.Wait(5000);
                }
            };
            var broadcaster = (DialogBroadcaster)DialogBroadcaster.Instance;
            var blocker = Task.Run(() => broadcaster.BroadcastDialogAsync(new DialogData { Title = "blocker", ContentType = "Blocker", Active = true }));
            Assert.That(blocked.Wait(5000), Is.True);

            var second = Task.CompletedTask;
            int first = DialogService.RegisterDialog(new DialogService.DialogInfo {
                Title = "first",
                ContentType = typeof(ValueVM).FullName,
                ResultCallback = _ => {
                    int id = DialogService.RegisterDialog("second", "", typeof(ValueVM).FullName);
                    second = broadcaster.BroadcastDialogAsync(Data(id, "second"));
                }
            });
            DialogService.CloseDialog(first);
            await Task.Delay(300);
            release.Set();
            await Task.WhenAll(blocker, second);
            await Task.Delay(300);
            await broadcaster.ClearDialogAsync("Blocker");

            Assert.That(ActiveTitle(), Is.EqualTo("second"));
            Assert.That(Messages(), Has.Member("ReceiveDialog second"));
        }

        [Test]
        public async Task ALateBroadcastOfAClosedDialog_IsNotSent() {
            int id = DialogService.RegisterDialog("closed", "", typeof(ValueVM).FullName);
            DialogService.CloseDialog(id);
            await WaitUntilAsync(() => Messages().Contains(ClearMessage), "the close is broadcast");

            await DialogBroadcaster.Instance.BroadcastDialogAsync(Data(id, "closed"));

            Assert.That(Messages().Last(), Is.EqualTo(ClearMessage));
            Assert.That(ActiveTitle(), Is.Null);
        }

        [Test]
        public async Task ALateBroadcastOfAClosedDialog_DoesNotReplaceTheOneOpenedBeforeItClosed() {
            int first = DialogService.RegisterDialog("first", "", typeof(ValueVM).FullName);
            int second = DialogService.RegisterDialog("second", "", typeof(ValueVM).FullName);
            await DialogBroadcaster.Instance.BroadcastDialogAsync(Data(second, "second"));
            // Not cleared, since the second one is open
            DialogService.CloseDialog(first);

            await DialogBroadcaster.Instance.BroadcastDialogAsync(Data(first, "first"));

            Assert.That(ActiveTitle(), Is.EqualTo("second"));
            Assert.That(Messages(), Has.No.Member("ReceiveDialog first"));
            DialogService.CloseDialog(second);
        }

        [Test]
        public async Task ALateBroadcastOfAClosedDialog_AheadOfItsClear_DoesNotHideTheNextOne() {
            // The late update runs in the result callback, so before the close starts its clear
            int second = 0;
            int first = 0;
            first = DialogService.RegisterDialog(new DialogService.DialogInfo {
                Title = "first",
                ContentType = typeof(ValueVM).FullName,
                ResultCallback = _ => {
                    second = DialogService.RegisterDialog("second", "", typeof(ValueVM).FullName);
                    DialogBroadcaster.Instance.BroadcastDialogAsync(Data(second, "second")).Wait();
                    DialogBroadcaster.Instance.BroadcastDialogAsync(Data(first, "first")).Wait();
                }
            });

            DialogService.CloseDialog(first);
            await Task.Delay(300);

            Assert.That(ActiveTitle(), Is.EqualTo("second"));
            Assert.That(Messages().Last(), Is.EqualTo("ReceiveDialog second"));
            DialogService.CloseDialog(second);
        }

        [Test]
        public async Task OfTwoOpenDialogs_TheNewerIsClearedAlsoWhenTheOlderClosesLast() {
            int older = DialogService.RegisterDialog("older", "", typeof(ValueVM).FullName);
            int newer = DialogService.RegisterDialog("newer", "", typeof(ValueVM).FullName);
            await DialogBroadcaster.Instance.BroadcastDialogAsync(Data(newer, "newer"));

            DialogService.CloseDialog(newer);
            DialogService.CloseDialog(older);

            await WaitUntilAsync(() => Messages().Last() == ClearMessage, "the clear is broadcast");
            Assert.That(ActiveTitle(), Is.Null);
        }

        [Test]
        public void TheDialogId_IsNotSentToTheClients() {
            var data = Data(5, "t");

            Assert.That(System.Text.Json.JsonSerializer.Serialize(data), Does.Not.Contain("DialogId"));
            Assert.That(Newtonsoft.Json.JsonConvert.SerializeObject(data), Does.Not.Contain("DialogId"));
        }

        private static readonly string ClearMessage = $"ClearDialog {typeof(ValueVM).FullName}";

        private static DialogData Data(int dialogId, string title) => new() {
            DialogId = dialogId,
            Title = title,
            ContentType = typeof(ValueVM).FullName,
            Active = true
        };

        private static string ActiveTitle() =>
            DialogBroadcaster.GetActiveDialogs().SingleOrDefault(data => data.ContentType == typeof(ValueVM).FullName)?.Title;

        private List<string> Messages() {
            lock (sent) {
                return [.. messages];
            }
        }

        private List<DialogData> Sent() {
            lock (sent) {
                return [.. sent];
            }
        }

        private static async Task WaitUntilAsync(Func<bool> condition, string because) {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (!condition()) {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), $"timed out waiting until {because}");
                await Task.Delay(20);
            }
        }
    }
}
