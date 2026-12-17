// SPDX-FileCopyrightText: 2026 Lukas Körber
// SPDX-License-Identifier: AGPL-3.0-only

using Bunit;
using Microsoft.AspNetCore.Components;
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
        cut.WaitForElement(".btn-delete-programme", ChainTimeout).Click();
        cut.WaitForElement("dialog", ChainTimeout);
        return cut;
    }

    [Fact]
    public void TheDismissButton_IsNotMarkedWithTheTrashIcon()
    {
        var cut = OpenDismissDialog();

        Assert.DoesNotContain("🗑", cut.Find(".btn-delete-programme").TextContent);
    }

    [Fact]
    public void TheDismissDialog_ConfirmsWithItsOwnText_NotTheDeleteText()
    {
        var cut = OpenDismissDialog();

        var confirm = cut.Find("dialog .modal-footer .btn-danger");
        Assert.Equal("ConfirmDismissBuiltInProgramYes", confirm.TextContent.Trim());
        Assert.DoesNotContain("ConfirmDeleteProgramYes", cut.Find("dialog").TextContent);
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
