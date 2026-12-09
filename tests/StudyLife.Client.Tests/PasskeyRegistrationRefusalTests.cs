// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using StudyLife.Client.Services;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

public class PasskeyRegistrationRefusalTests
{
    private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
        new(status) { Content = JsonContent.Create(body) };

    [Fact]
    public async Task Forbidden_WithDeviceBoundReason_IsRecognised()
    {
        using var response = Json(HttpStatusCode.Forbidden, new RegistrationGateErrorDto { Reason = RegistrationGateReasons.DeviceBoundRequired });
        Assert.True(await PasskeyRegistrationRefusal.IsDeviceBoundRequiredAsync(response));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "invite_invalid")]
    [InlineData(HttpStatusCode.Forbidden, "closed")]
    [InlineData(HttpStatusCode.BadRequest, "device_bound_required")]
    public async Task OtherRefusals_AreNot(HttpStatusCode status, string reason)
    {
        using var response = Json(status, new RegistrationGateErrorDto { Reason = reason });
        Assert.False(await PasskeyRegistrationRefusal.IsDeviceBoundRequiredAsync(response));
    }

    [Fact]
    public async Task Forbidden_WithoutJsonBody_IsNot()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("nope") };
        Assert.False(await PasskeyRegistrationRefusal.IsDeviceBoundRequiredAsync(response));
    }
}
