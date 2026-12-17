// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using StudyLife.Client.Models;
using StudyLife.Client.Pages;
using StudyLife.Shared;

namespace StudyLife.Client.Tests;

/// <summary>
/// Hiding the built-in programme is not destructive (it only sets a per-user flag; the programme itself
/// is code), so its confirmation must not borrow the delete wording or icon, and a stray Enter right
/// after it opens must back out rather than confirm. Texts render as their keys in these tests (see
/// AiConsentFixtures.Register).
/// </summary>
public class SetupDismissBuiltInProgramTests : PageBunitTest
{
    private IRenderedComponent<Setup> OpenDismissDialog()
    {
        // The built-in programme is active (no active programme id) and an own one exists to fall back to.
        Arrange(server => server.OnJson("GET api/studyprograms", new[]
        {
            new StudyProgramSummaryDto { Id = null, Name = "Built-in", IsBuiltIn = true },
            new StudyProgramSummaryDto { Id = 7, Name = "My programme" },
        }));
        var cut = Render<Setup>();
        cut.WaitForElement(".btn-dismiss-programme", ChainTimeout).Click();
        cut.WaitForElement("dialog", ChainTimeout);
        return cut;
    }

    [Fact]
    public void TheDismissButton_IsNotMarkedWithTheTrashIcon()
    {
        var cut = OpenDismissDialog();

        Assert.DoesNotContain("🗑", cut.Find(".btn-dismiss-programme").TextContent);
    }

    [Fact]
    public void TheDismissDialog_ConfirmsWithItsOwnText_NotTheDeleteText()
    {
        var cut = OpenDismissDialog();

        var confirm = cut.Find("dialog .modal-footer .btn-primary");
        Assert.Equal("ConfirmDismissBuiltInProgramYes", confirm.TextContent.Trim());
        Assert.DoesNotContain("ConfirmDeleteProgramYes", cut.Find("dialog").TextContent);
    }

    [Fact]
    public void TheDismissButtonAndConfirm_AreNotStyledAsDestructive()
    {
        var cut = OpenDismissDialog();

        Assert.Empty(cut.FindAll(".btn-danger"));
    }

    [Fact]
    public void WhenHidden_TheRestoreButton_PostsRestoreAndListsTheBuiltInAgain()
    {
        var restored = false;
        var mine = new StudyProgramSummaryDto { Id = 7, Name = "My programme" };
        var builtIn = new StudyProgramSummaryDto { Id = null, Name = "Built-in", IsBuiltIn = true };
        Arrange(server => server
            .OnJson("GET api/settings", new UserSettings { ActiveStudyProgramId = 7, BuiltInProgramDismissed = true })
            .On("GET api/studyprograms", _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(restored ? new[] { builtIn, mine } : new[] { mine }),
            })
            .On("POST api/settings/builtin-program/restore", _ =>
            {
                restored = true;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new UserSettingsDto { ActiveStudyProgramId = 7, BuiltInProgramDismissed = false }),
                };
            }));
        var cut = Render<Setup>();
        var button = cut.WaitForElement(".btn-restore-programme", ChainTimeout);
        Assert.Contains("RestoreBuiltInProgramButton", button.TextContent);
        Assert.Single(cut.FindAll(".programme-select option"));

        button.Click();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".programme-select option").Count), ChainTimeout);
        Assert.Empty(cut.FindAll(".btn-restore-programme"));
    }

    [Fact]
    public void TheDismissDialog_PutsInitialFocusOnCancel()
    {
        var cut = OpenDismissDialog();

        var cancel = cut.Find("dialog .modal-footer .btn-secondary");
        var open = Ctx.JSInterop.Invocations["studylifeModal.open"].Single();
        var focusTarget = Assert.IsType<ElementReference>(open.Arguments[1]);
        // A captured element carries its reference id in the blazor:elementreference attribute.
        Assert.Equal(focusTarget.Id, cancel.GetAttribute("blazor:elementreference"));
    }
}
