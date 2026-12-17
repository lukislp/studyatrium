// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using StudyLife.Client.Models;
using StudyLife.Client.Services;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>Base for tests that render a whole routed page (Setup, Dashboard, ...): registers the
/// services the pages share, with a scripted server behind the HTTP client.</summary>
public abstract class PageBunitTest : ConsentBunitTest
{
    /// <summary>The app's services, with the scripted server behind the HTTP client and the browser-only
    /// parts replaced by the same no-op / fake implementations the other page tests use.</summary>
    private protected ScriptedServer Arrange(Action<ScriptedServer>? script = null)
    {
        var server = new ScriptedServer()
            .OnJson("GET api/settings", new UserSettings())
            .OnJson("GET api/courses", new[] { new CourseDto { Id = 1, Name = "Math", Code = "M1", Icon = "M", Color = "#112233" } })
            .OnJson("GET api/sessions", Array.Empty<StudySession>())
            .OnJson("GET api/notes", Array.Empty<NoteDto>())
            .OnJson("GET api/auth/methods", new AuthMethodsDto { PasswordSignIn = true });
        script?.Invoke(server);
        var state = AiConsentFixtures.Register(Ctx, server);
        var js = new StubJSRuntime();
        Services.AddSingleton(new SessionTokenStore(js));
        Services.AddSingleton<IClientPlatform>(new FakePlatform());
        Services.AddSingleton<IServerLinks>(new HttpServerLinks(new HttpClient { BaseAddress = new Uri("https://studylife.test/") }));
        Services.AddSingleton<INativeAppAuth>(new NoNativeAppAuth());
        Services.AddSingleton<INativePush>(new NoNativePush());
        Services.AddSingleton<INativeIcsIntake>(new NoNativeIcsIntake());
        Services.AddSingleton<INativeHealthData>(new NoNativeHealthData());
        Services.AddSingleton<INativeTelemetry>(new NoNativeTelemetry());
        Services.AddSingleton<IFileDownloadService>(new RecordingFileDownloads());
        Services.AddSingleton<NotificationService>();
        Services.AddSingleton<TimerService>();
        Ctx.JSInterop.Setup<bool>("isNarrowViewport").SetResult(false);
        _ = state;
        return server;
    }
}
