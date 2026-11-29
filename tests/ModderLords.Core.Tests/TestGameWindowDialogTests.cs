using System.Runtime.InteropServices;
using ModderLords.Core.Testing;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>
/// A message box that stops a test run is written into the run's output, title, text and buttons, since a minimized
/// game's box may never be seen. Built from hidden windows, so nothing shows on the desktop.
/// </summary>
public class TestGameWindowDialogTests
{
    [Fact]
    public void A_message_box_is_reported_with_its_title_text_and_buttons()
    {
        if (!OperatingSystem.IsWindows()) return;
        var box = CreateWindowEx(0, "STATIC", "Mod change detected", 0, 0, 0, 300, 200, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, box);
        try
        {
            Child(box, "STATIC", "The mods have changed.\r\nContinue?");
            Child(box, "BUTTON", "&OK");
            Child(box, "BUTTON", "Cancel");

            Assert.Equal("\"Mod change detected\": The mods have changed. Continue? [OK] [Cancel]", TestGameWindow.DialogText(box));
        }
        finally { DestroyWindow(box); }
    }

    [Fact]
    public void The_Safe_Mode_box_No_button_is_found_by_its_caption()
    {
        if (!OperatingSystem.IsWindows()) return;
        var box = CreateWindowEx(0, "STATIC", TestGameWindow.SafeModeTitle, 0, 0, 0, 300, 200, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        try
        {
            Child(box, "STATIC", "Game shut down unexpectedly on previous session. Would you like to enable safe mode?");
            var yes = CreateWindowEx(0, "BUTTON", "&Yes", WS_CHILD, 0, 0, 100, 20, box, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            var no = CreateWindowEx(0, "BUTTON", "&No", WS_CHILD, 0, 0, 100, 20, box, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

            Assert.Equal(no, TestGameWindow.FindButton(box, "No"));
            Assert.Equal(yes, TestGameWindow.FindButton(box, "Yes"));
            Assert.Null(TestGameWindow.FindButton(box, "Cancel"));
        }
        finally { DestroyWindow(box); }
    }

    private static void Child(IntPtr parent, string cls, string text) =>
        Assert.NotEqual(IntPtr.Zero, CreateWindowEx(0, cls, text, WS_CHILD, 0, 0, 100, 20, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));

    private const uint WS_CHILD = 0x40000000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
}
