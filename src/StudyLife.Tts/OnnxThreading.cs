// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

namespace StudyLife.Tts;

/// <summary>
/// How many threads one ONNX Runtime session may use. ORT sizes its intra-op pool from the
/// host's physical core count and knows nothing about a container CPU quota, so on an 8-core node
/// a pod limited to 900m (cgroup cpu.max "90000 100000") ran ~8 compute threads on 0.9 CPU and
/// spent most of its time throttled by the CFS: en_US-ljspeech-high took 10-30 s for three words.
/// .NET's <see cref="Environment.ProcessorCount"/> does honour the quota (it rounds the quota up,
/// so 0.9 CPU reports 1), which makes it the right input; pass it in so this stays pure.
/// </summary>
public static class OnnxThreading
{
    /// <summary>Intra-op threads = usable CPUs (at least 1); inter-op = 1 because the graph runs sequentially.</summary>
    public static (int IntraOp, int InterOp) For(int processorCount) => (Math.Max(1, processorCount), 1);
}
