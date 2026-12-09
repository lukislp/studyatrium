// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using StudyLife.Shared;

namespace StudyLife.Client.Services;

/// <summary>Reads the server's refusal of a new passkey that the instance policy does not accept
/// (register/complete, any registration path). Lets the three registration screens (create account,
/// add a passkey, link a device) show the same message instead of a generic failure.</summary>
public static class PasskeyRegistrationRefusal
{
    /// <summary>True when the response is the 403 with reason <c>device_bound_required</c>: the instance
    /// accepts only device-bound passkeys and the one just created is a synced one.</summary>
    public static async Task<bool> IsDeviceBoundRequiredAsync(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.Forbidden) return false;
        try
        {
            var gate = await response.Content.ReadFromJsonAsync<RegistrationGateErrorDto>();
            return gate?.Reason == RegistrationGateReasons.DeviceBoundRequired;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
