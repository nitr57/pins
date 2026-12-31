#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Equipment.SDK.TelescopeSDKs.OnStepXSDK;
using System;
using System.Collections.Generic;

namespace NINA.Test.Equipment.OnStepX {

    /// <summary>
    /// A scripted OnStepX controller. A command not scripted is answered like the firmware answers an unknown one: a
    /// bare "0", except the commands the firmware never answers (moves, pulses, stops, move and tracking rates). Reads
    /// never wait, a missing byte is an immediate timeout.
    /// </summary>
    internal sealed class FakeOnStepXPort : IOnStepXPort {
        public const string Ack = "\u0006";

        private readonly Dictionary<string, Queue<string?>> replies = new();
        private readonly Queue<char> incoming = new();

        public List<string> Written { get; } = [];

        /// <summary>The thread that last wrote each command.</summary>
        public System.Collections.Concurrent.ConcurrentDictionary<string, Thread> WrittenOn { get; } = new();

        public string PortName => "/dev/fake";

        public bool IsOpen { get; private set; }

        public int Unread => incoming.Count;

        /// <summary>The reply to a command not scripted; the firmware answers an unknown command with a bare "0".</summary>
        public string? DefaultReply { get; set; } = "0";

        /// <summary>
        /// Answers :GRH# and :GDH# from the script of :GR# and :GD# (with zeros for the decimals) unless they have their
        /// own, as OnStepX 10.20a does. False is a firmware without them: it answers a bare "0".
        /// </summary>
        public bool HighPrecision { get; set; } = true;

        private readonly Dictionary<string, Queue<Exception>> writeFailures = new();

        /// <summary>
        /// Thrown by every write while set: an <see cref="System.IO.IOException"/> like a port whose device was
        /// unplugged, a <see cref="TimeoutException"/> like a write the stalled process did not get out in time.
        /// </summary>
        public Exception? FailWrites { get; set; }

        /// <summary>Called after each command is written and its reply is waiting, while the driver has not read it yet.</summary>
        public Action<string>? AfterWrite { get; set; }

        /// <summary>The next <paramref name="times"/> writes of <paramref name="command"/> throw <paramref name="failure"/>.</summary>
        public FakeOnStepXPort FailWritesOf(string command, Exception failure, int times = 1) {
            var failures = new Queue<Exception>();
            for (int i = 0; i < times; i++) {
                failures.Enqueue(failure);
            }
            writeFailures[command] = failures;
            return this;
        }

        /// <summary>The replies to <paramref name="command"/> in order, the last one repeating; null is no reply.</summary>
        public FakeOnStepXPort On(string command, params string?[] replySequence) {
            replies[command] = new Queue<string?>(replySequence);
            return this;
        }

        /// <summary>Bytes already waiting before the next command, e.g. a late reply.</summary>
        public void Preload(string bytes) {
            foreach (char c in bytes) {
                incoming.Enqueue(c);
            }
        }

        /// <summary>A UMi17S as it answered on 2026-10-09: at home, not tracking.</summary>
        public static FakeOnStepXPort Umi17S() => new FakeOnStepXPort()
            .On(Ack, "P")
            .On(":GVP#", "On-Step#")
            .On(":GVN#", "10.20a#")
            .On(":GVD#", "Dec  1 2025#")
            .On(":GVT#", "11:55:45#")
            .On(":GU#", "nNpEW260#")
            .On(":GR#", "04:00:15#")
            .On(":GD#", "+90*00:00#")
            .On(":Gm#", "W#")
            .On(":GX90#", "1.00#")
            .On(":Pbvg#", "UMi17S|1.0.7#")
            .On(":Pbc#", "1#")
            .On(":PbC#", "1#")
            .On(":GA#", "+48*40:00#")
            .On(":GZ#", "000*00:01#")
            .On(":GS#", "22:43:54#")
            .On(":GtH#", "+48*40:00.000#")
            .On(":GgH#", "-008*14:00.000#")
            .On(":GC#", "10/09/26#")
            .On(":GL#", "22:57:00#")
            .On(":GG#", "-02:00#")
            .On(":GX97#", "3.5#")
            .On(":hP#", "1")
            .On(":GX96#", "E#")
            .On(":Gh#", "-10*#")
            .On(":Go#", "85*#")
            .On(":GXE9#", "60#")
            .On(":GXEA#", "40#")
            .On(":GXTR#", "0.00000000#")
            .On(":GXTD#", "0.00000000#")
            .On(":hC#", (string?)null)
            .On(":GE#", "00#");

        public void Open() => IsOpen = true;

        public void Close() => IsOpen = false;

        public void Write(string text) {
            if (!IsOpen) {
                throw new InvalidOperationException("port closed");
            }
            if (FailWrites is { } failure) {
                throw failure;
            }
            if (writeFailures.TryGetValue(text, out var failures) && failures.TryDequeue(out var commandFailure)) {
                throw commandFailure;
            }

            Written.Add(text);
            WrittenOn[text] = Thread.CurrentThread;
            string? reply = IsBlind(text) ? null : DefaultReply;
            if (replies.TryGetValue(text, out var sequence)) {
                reply = Next(sequence);
            } else if (HighPrecision && text is ":GRH#" or ":GDH#" && replies.TryGetValue(text.Replace("H", ""), out var coarse)) {
                reply = Next(coarse);
                if (reply is not null && reply.EndsWith('#')) {
                    reply = reply.Replace("#", text == ":GRH#" ? ".0000#" : ".000#");
                }
            }
            if (reply is not null) {
                Preload(reply);
            }

            AfterWrite?.Invoke(text);
        }

        private static string? Next(Queue<string?> sequence) => sequence.Count > 1 ? sequence.Dequeue() : sequence.Peek();

        /// <summary>:Mg pulses, :Mn# moves, :Q stops, :R move rates, :TQ# and the other tracking rates, :hF#: no reply.</summary>
        private static bool IsBlind(string command) =>
            command.StartsWith(":Mg", StringComparison.Ordinal)
            || command is ":Mn#" or ":Ms#" or ":Me#" or ":Mw#" or ":TQ#" or ":TL#" or ":TS#" or ":TK#" or ":hF#"
            || command.StartsWith(":Q", StringComparison.Ordinal)
            || (command.Length == 4 && command.StartsWith(":R", StringComparison.Ordinal) && char.IsDigit(command[2]));

        public int ReadByte(TimeSpan timeout) => incoming.Count > 0 ? incoming.Dequeue() : -1;

        public void DiscardInBuffer() => incoming.Clear();

        public void Dispose() => IsOpen = false;
    }
}
