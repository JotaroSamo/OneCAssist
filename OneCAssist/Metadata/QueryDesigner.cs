using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace OneCAssist.Metadata;

// Only use the designer that launched this client. Never guess based on another open base.
internal static class QueryDesigner
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr ExitStatus, Peb, Affinity, Priority, ProcessId, ParentId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass,
        out ProcessBasicInformation info, int size, out int returned);

    internal static LiveCatalog Read(int clientId)
    {
        try
        {
            using var client = Process.GetProcessById(clientId);
            int size = Marshal.SizeOf<ProcessBasicInformation>();
            if (NtQueryInformationProcess(client.Handle, 0, out var info, size, out int returned) != 0 ||
                returned != size || info.ProcessId != clientId || info.ParentId <= 0) return new();
            using var parent = Process.GetProcessById(info.ParentId.ToInt32());
            if (!EditorReader.IsOneCProcess((uint)parent.Id) || parent.StartTime > client.StartTime ||
                parent.SessionId != client.SessionId || parent.MainWindowHandle == IntPtr.Zero) return new();
            var title = parent.MainWindowTitle;
            if (!title.Contains("Конфигуратор", StringComparison.OrdinalIgnoreCase) &&
                !title.Contains("Designer", StringComparison.OrdinalIgnoreCase)) return new();
            var root = AutomationElement.FromHandle(parent.MainWindowHandle);
            if (root.Current.ProcessId == parent.Id) return LiveCatalog.Read(root);
        }
        catch (Exception ex) { Log.Debug("Дерево для консоли недоступно: " + ex.GetType().Name); }
        return new();
    }
}
