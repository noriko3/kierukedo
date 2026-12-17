using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Forms;

sealed class CopyWindow : Form {
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h,int id,uint mods,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr h);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags,UIntPtr size);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr h);

    readonly NotifyIcon icon = new NotifyIcon();
    readonly Timer timer = new Timer { Interval = 150 };
    readonly Stopwatch age = new Stopwatch();
    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
    bool busy, quitting;
    readonly ToolStripMenuItem notifyEmpty = new ToolStripMenuItem("Notify when nothing is selected") { CheckOnClick=true };
    static bool Put(uint format, byte[] data) {
        if(format==0) return false;
        IntPtr mem=GlobalAlloc(0x42,(UIntPtr)(uint)data.Length);
        if(mem==IntPtr.Zero) return false;
        try {
            IntPtr ptr=GlobalLock(mem);
            if(ptr==IntPtr.Zero) return false;
            try { Marshal.Copy(data,0,ptr,data.Length); }
            finally { GlobalUnlock(mem); }
            if(SetClipboardData(format,mem)==IntPtr.Zero) return false;
            mem=IntPtr.Zero;
            return true;
        } finally { if(mem!=IntPtr.Zero) GlobalFree(mem); }
    }
    bool Copy(string text,uint before) {
        if(!OpenClipboard(Handle)) return false;
        try {
            if(GetClipboardSequenceNumber()!=before || !EmptyClipboard()) return false;
            if(!Put(RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"),new byte[4])
                || !Put(RegisterClipboardFormat("CanIncludeInClipboardHistory"),new byte[4])
                || !Put(RegisterClipboardFormat("CanUploadToCloudClipboard"),new byte[4])) return false;
            byte[] data=Encoding.Unicode.GetBytes(text+"\0");
            try { if(!Put(13,data)) return false; }
            finally { Array.Clear(data,0,data.Length); }
            age.Restart();
            timer.Start();
            return true;
        } finally { CloseClipboard(); }
    }
    void Check() {
        if(age.IsRunning) {
            if(!quitting && age.ElapsedMilliseconds<15000) return;
            if(!OpenClipboard(Handle)) {
                icon.Text="kierukedo - clipboard busy, retrying";
                return;
            }
            try {
                // Check ownership while holding the clipboard lock.
                if(GetClipboardOwner()!=Handle) {
                    icon.Text="kierukedo - owner changed, skipped";
                } else if(!EmptyClipboard()) {
                    icon.Text="kierukedo - clear failed, retrying";
                    return;
                } else {
                    icon.Text="kierukedo - cleared";
                }
            } finally { CloseClipboard(); }
            age.Reset();
            timer.Stop();
        }
        if(quitting) Application.ExitThread();
    }
    static string Selection() {
        AutomationElement el=AutomationElement.FocusedElement;
        object pattern;
        if(el==null || el.Current.IsPassword || !el.TryGetCurrentPattern(TextPattern.Pattern,out pattern)) return null;
        var ranges=((TextPattern)pattern).GetSelection();
        if(ranges==null || ranges.Length==0) return String.Empty;
        if(ranges.Length!=1) return null;
        string s=ranges[0].GetText(65537);
        return s==null || s.Length>65536 || s.IndexOf('\0')>=0 ? null : s;
    }
    protected override void WndProc(ref Message m) {
        if(m.Msg==0x312 && m.WParam.ToInt32()==1) {
            if(busy || quitting) return;
            busy=true;
            IntPtr window=GetForegroundWindow();
            uint before=GetClipboardSequenceNumber();
            Stopwatch wait=Stopwatch.StartNew();
            System.Threading.ThreadPool.QueueUserWorkItem(delegate(object state) {
                string s=null;
                try { s=Selection(); } catch(Exception) {}
                try {
                    BeginInvoke((Action)delegate {
                        busy=false;
                        if(quitting) return;
                        if(s==String.Empty) {
                            if(notifyEmpty.Checked)
                                icon.ShowBalloonTip(2000,"kierukedo","No text selected. Clipboard unchanged.",ToolTipIcon.Info);
                            return;
                        }
                        if(s!=null && wait.ElapsedMilliseconds<3000 && window==GetForegroundWindow() && Copy(s,before)) {
                            icon.Text="kierukedo - copied (15s)";
                            System.Media.SystemSounds.Asterisk.Play();
                        } else {
                            System.Media.SystemSounds.Hand.Play();
                            icon.ShowBalloonTip(2000,"kierukedo","Copy failed. Do not paste. Select visible text and retry.",ToolTipIcon.Warning);
                        }
                        s=null;
                    });
                } catch(InvalidOperationException) {}
            });
            return;
        }
        base.WndProc(ref m);
    }
    [STAThread] static void Main() {
        Application.EnableVisualStyles();
        using(CopyWindow w=new CopyWindow()) w.Run();
    }
    void Run() {
        if(!RegisterHotKey(Handle,1,0x4003,0x43)) {
            MessageBox.Show("Ctrl+Alt+C is already in use or unavailable.","kierukedo");
            return;
        }
        try {
            icon.Icon=SystemIcons.Shield;
            icon.Text="kierukedo - ready";
            icon.ContextMenuStrip=new ContextMenuStrip();
            icon.ContextMenuStrip.Items.Add(notifyEmpty);
            icon.ContextMenuStrip.Items.Add("Clear temporary copy and exit",null,delegate { quitting=true; Check(); });
            timer.Tick+=delegate { Check(); };
            icon.Visible=true;
            icon.ShowBalloonTip(2000,"kierukedo","ready - Ctrl+Alt+C",ToolTipIcon.Info);
            Application.Run();
        } finally {
            UnregisterHotKey(Handle,1);
            timer.Dispose();
            icon.Visible=false;
            icon.Dispose();
        }
    }
}
