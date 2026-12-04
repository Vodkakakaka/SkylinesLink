using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SkylinesLink.Setup;

[SupportedOSPlatform("windows")]
internal static class SetupDialogs
{
    internal const int Cancel = 2;
    private const int Ok = 1;
    private const uint Created = 0, ButtonClicked = 2;
    private const uint ClickButton = 0x466, StartMarquee = 0x46b, EnableButton = 0x46f;
    private const uint CommandLinks = 0x0010, Marquee = 0x0400;
    private const uint CommonOk = 0x0001, CommonCancel = 0x0008;
    private const string Title = "SkylinesLink";

    internal static int Choose(string heading, string content, IReadOnlyList<(int Id, string Label)> buttons,
        bool links = false) => Show(heading, content, buttons, CommonCancel, Cancel, links ? CommandLinks : 0);

    internal static void Notify(string heading, string content, bool error = false) =>
        Show(heading, content, [], CommonOk, Ok, 0, icon: error ? 0xfffe : 0xfffd);

    internal static LocalModInstallResult Install(string heading, string content, Func<LocalModInstallResult> action)
    {
        Task<LocalModInstallResult>? worker = null;
        try
        {
            Show(heading, content, [], CommonOk, Ok, Marquee, callback: (window, message, _, _, _) =>
            {
                if (message == Created)
                {
                    SendMessageW(window, EnableButton, Ok, 0);
                    SendMessageW(window, StartMarquee, 1, 0);
                    worker = Task.Run(action);
                    _ = worker.ContinueWith(_ =>
                    {
                        PostMessageW(window, EnableButton, Ok, 1);
                        PostMessageW(window, ClickButton, Ok, 0);
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                return message == ButtonClicked && worker?.IsCompleted != true ? 1 : 0;
            });
        }
        catch
        {
            // Even a dialog failure must leave the installation with its real terminal result.
            worker?.GetAwaiter().GetResult();
            throw;
        }
        return (worker ?? throw new InvalidOperationException("The installation did not start.")).GetAwaiter().GetResult();
    }

    private static int Show(string heading, string content, IReadOnlyList<(int Id, string Label)> actions,
        uint commonButtons, int defaultButton, uint flags, DialogCallback? callback = null, int icon = 0)
    {
        var allocated = new List<nint>();
        try
        {
            nint Text(string value)
            {
                nint pointer = Marshal.StringToCoTaskMemUni(value);
                allocated.Add(pointer);
                return pointer;
            }

            nint buttons = 0;
            if (actions.Count != 0)
            {
                int stride = Marshal.SizeOf<NativeButton>();
                buttons = Marshal.AllocCoTaskMem(checked(actions.Count * stride));
                allocated.Add(buttons);
                for (int i = 0; i < actions.Count; i++)
                    Marshal.StructureToPtr(new NativeButton { Id = actions[i].Id, Text = Text(actions[i].Label) },
                        buttons + i * stride, false);
            }

            var settings = new DialogSettings
            {
                Size = (uint)Marshal.SizeOf<DialogSettings>(),
                Flags = flags,
                CommonButtons = commonButtons,
                Title = Text(Title),
                Icon = icon,
                Heading = Text(heading),
                Content = Text(content),
                ButtonCount = (uint)actions.Count,
                Buttons = buttons,
                DefaultButton = defaultButton,
                Callback = callback == null ? 0 : Marshal.GetFunctionPointerForDelegate(callback),
                Width = 290
            };
            int result = TaskDialogIndirect(in settings, out int selected, 0, 0);
            GC.KeepAlive(callback);
            Marshal.ThrowExceptionForHR(result);
            return selected;
        }
        finally
        {
            foreach (nint pointer in allocated) Marshal.FreeCoTaskMem(pointer);
        }
    }

    internal static string? ChooseFolder(string prompt)
    {
        string? path = null;
        Exception? failure = null;
        var picker = new Thread(() =>
        {
            try { path = BrowseForFolder(prompt); }
            catch (Exception error) { failure = error; }
        });
        picker.SetApartmentState(ApartmentState.STA);
        picker.Start();
        picker.Join();
        if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        return path;
    }

    private static string? BrowseForFolder(string prompt)
    {
        Marshal.ThrowExceptionForHR(OleInitialize(0));
        nint title = 0, item = 0, displayName = 0;
        try
        {
            title = Marshal.StringToCoTaskMemUni(prompt);
            displayName = Marshal.AllocCoTaskMem(260 * sizeof(char));
            const uint browseFileSystemFolders = 0x0001, editPath = 0x0010, resizableDialog = 0x0040, hideCreateFolder = 0x0200;
            var settings = new BrowseSettings
            {
                Title = title,
                DisplayName = displayName,
                Flags = browseFileSystemFolders | editPath | resizableDialog | hideCreateFolder
            };
            item = SHBrowseForFolderW(ref settings);
            if (item == 0) return null;
            var path = new StringBuilder(32768);
            return SHGetPathFromIDListEx(item, path, (uint)path.Capacity, 0) ? path.ToString() : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(item);
            Marshal.FreeCoTaskMem(title);
            Marshal.FreeCoTaskMem(displayName);
            OleUninitialize();
        }
    }

    internal static void Fatal(string content) => MessageBoxW(0, content, Title, 0x10);

    // The Common Controls SDK declares both structures under byte packing.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct NativeButton { internal int Id; internal nint Text; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct DialogSettings
    {
        internal uint Size;
        internal nint Owner, Instance;
        internal uint Flags, CommonButtons;
        internal nint Title, Icon, Heading, Content;
        internal uint ButtonCount;
        internal nint Buttons;
        internal int DefaultButton;
        internal uint RadioCount;
        internal nint RadioButtons;
        internal int DefaultRadio;
        internal nint Verification, ExpandedText, ExpandedControl, CollapsedControl, FooterIcon, Footer, Callback, CallbackData;
        internal uint Width;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BrowseSettings
    {
        internal nint Owner, Root, DisplayName, Title;
        internal uint Flags;
        internal nint Callback, CallbackData;
        internal int Image;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DialogCallback(nint window, uint message, nuint parameter, nint detail, nint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern int TaskDialogIndirect(in DialogSettings settings, out int selected, nint radio, nint verification);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint window, uint message, nuint parameter, nint detail);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nuint parameter, nint detail);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint owner, string text, string title, uint flags);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void OleUninitialize();
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern nint SHBrowseForFolderW(ref BrowseSettings settings);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHGetPathFromIDListEx(nint item, StringBuilder path, uint capacity, uint flags);
}
