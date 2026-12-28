// A system dialog whose buttons name the outcome, which a message box cannot do. Needs app.manifest.

using System;
using System.Runtime.InteropServices;

static class Question
{
    // The second button is the safe choice and the default. Closing the dialog chooses it, too.
    internal static bool Ask(IntPtr owner, string question, string text, string action, string keep)
    {
        bool check = false;
        return Show(owner, question, text, new[] { action, keep }, 1, null, ref check) == 0;
    }

    // Returns the index of the button, or -1 if the dialog was closed. standard is the button that Enter chooses. check is
    // whether the box with the text checkText is ticked.
    internal static int Choose(IntPtr owner, string question, string text, string[] choices, int standard, string checkText, ref bool check)
    {
        return Show(owner, question, text, choices, standard, checkText, ref check);
    }

    static int Show(IntPtr owner, string question, string text, string[] choices, int standard, string checkText, ref bool check)
    {
        const int FirstId = 100;
        const uint AllowCancel = 0x8, Checked = 0x100, CenterOnOwner = 0x1000;

        int size = Marshal.SizeOf(typeof(DialogButton));
        IntPtr buttons = Marshal.AllocHGlobal(choices.Length * size);
        IntPtr[] texts = Array.ConvertAll(choices, new Converter<string, IntPtr>(Marshal.StringToHGlobalUni));
        try
        {
            for (int i = 0; i < choices.Length; i++)
            {
                Marshal.StructureToPtr(new DialogButton { Id = FirstId + i, Text = texts[i] }, buttons + i * size, false);
            }
            var config = new DialogConfig
            {
                Size = (uint)Marshal.SizeOf(typeof(DialogConfig)), Owner = owner,
                Flags = AllowCancel | CenterOnOwner | (check ? Checked : 0),
                Title = "CopyPasteFile", Question = question, Text = text, CheckText = checkText,
                ButtonCount = (uint)choices.Length, Buttons = buttons, DefaultButton = FirstId + standard
            };
            int pressed, radio;
            Marshal.ThrowExceptionForHR(TaskDialogIndirect(ref config, out pressed, out radio, out check));
            return pressed >= FirstId ? pressed - FirstId : -1;
        }
        finally
        {
            Marshal.FreeHGlobal(buttons);
            Array.ForEach(texts, Marshal.FreeHGlobal);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct DialogButton
    {
        public int Id;
        public IntPtr Text;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    struct DialogConfig
    {
        public uint Size;
        public IntPtr Owner, Instance;
        public uint Flags, CommonButtons;
        public string Title;
        public IntPtr Icon;
        public string Question, Text;
        public uint ButtonCount;
        public IntPtr Buttons;
        public int DefaultButton;
        public uint RadioButtonCount;
        public IntPtr RadioButtons;
        public int DefaultRadioButton;
        public string CheckText, MoreText, HideMoreText, ShowMoreText;
        public IntPtr FooterIcon;
        public string Footer;
        public IntPtr Callback, CallbackData;
        public uint Width;
    }

    [DllImport("comctl32.dll", CharSet = CharSet.Unicode)]
    static extern int TaskDialogIndirect(ref DialogConfig config, out int button, out int radioButton,
        [MarshalAs(UnmanagedType.Bool)] out bool check);
}
