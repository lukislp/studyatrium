// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using StudyLife.Tts;

namespace StudyLife.Tts.Tests;

public class OnnxThreadingTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(8, 8)]
    public void Intra_op_follows_the_usable_cpu_count(int cpus, int expected) =>
        Assert.Equal(expected, OnnxThreading.For(cpus).IntraOp);

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Never_drops_below_one_thread(int cpus) =>
        Assert.Equal(1, OnnxThreading.For(cpus).IntraOp);

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    public void Inter_op_is_always_one(int cpus) =>
        Assert.Equal(1, OnnxThreading.For(cpus).InterOp);
}
