using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Forms;

sealed class CopyWindow : Form {
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h,int id,uint mods,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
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
    const int SelectionTimeout=3000;
    readonly Timer watchdog=new Timer { Interval=SelectionTimeout };
    Stopwatch pending;
    int workers;
    bool quitting;
    readonly ContextMenuStrip menu=new ContextMenuStrip();
    readonly ToolStripMenuItem customItem=new ToolStripMenuItem("Custom...");
    readonly ToolStripMenuItem notifyEmpty = new ToolStripMenuItem("Notify when nothing is selected") { CheckOnClick=true };
    const int DefaultSeconds=15, MaxSeconds=300;
    readonly string settingsPath;
    readonly ToolStripMenuItem delayMenu=new ToolStripMenuItem();
    int seconds=DefaultSeconds;
    int activeSeconds;

    internal CopyWindow(string settingsPath) {
        this.settingsPath=settingsPath;
        try {
            using(var file=File.OpenRead(settingsPath)) {
                // Bound the read even if the file is replaced or grows.
                byte[] bytes=new byte[33];
                int count=0, n;
                while(count<bytes.Length && (n=file.Read(bytes,count,bytes.Length-count))>0) count+=n;
                int saved;
                if(count<bytes.Length && Int32.TryParse(System.Text.Encoding.UTF8.GetString(bytes,0,count),out saved)
                    && saved>=1 && saved<=MaxSeconds) seconds=saved;
            }
        } catch(IOException) {
            // Missing or unreadable settings use the default.
        } catch(UnauthorizedAccessException) {}

        foreach(int preset in new int[] {5,10,15,30,60}) {
            var item=new ToolStripMenuItem(preset+" s") { Tag=preset };
            item.Click+=delegate { SetSeconds((int)item.Tag); };
            delayMenu.DropDownItems.Add(item);
        }
        customItem.Click+=delegate { ChooseSeconds(); };
        delayMenu.DropDownItems.Add(customItem);
        menu.Items.Add(delayMenu);
        menu.Items.Add(notifyEmpty);
        menu.Items.Add("Clear temporary copy and exit",null,delegate { quitting=true; Check(); });
        timer.Tick+=delegate { Check(); };
        watchdog.Tick+=delegate {
            if(pending!=null && pending.ElapsedMilliseconds>=SelectionTimeout) FinishRequest(pending);
        };
        UpdateDelayMenu();
    }
    void UpdateDelayMenu() {
        delayMenu.Text="Clear after ("+seconds+" s)";
        bool matched=false;
        foreach(ToolStripMenuItem item in delayMenu.DropDownItems) {
            if(item==customItem) continue;
            item.Checked=(int)item.Tag==seconds;
            matched|=item.Checked;
        }
        customItem.Checked=!matched;
    }
    void SetSeconds(int value) {
        seconds=value;
        UpdateDelayMenu();
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
            File.WriteAllText(settingsPath,seconds.ToString());
        } catch(IOException) {
            WarnSaveFailed();
        } catch(UnauthorizedAccessException) {
            WarnSaveFailed();
        }
    }
    void WarnSaveFailed() {
        icon.ShowBalloonTip(3000,"kierukedo","Could not save timer. Change applies only to this session.",ToolTipIcon.Warning);
    }
    void ChooseSeconds() {
        using(var dialog=new Form { Text="kierukedo", FormBorderStyle=FormBorderStyle.FixedDialog,
            StartPosition=FormStartPosition.CenterScreen, ClientSize=new Size(280,112),
            TopMost=true, MinimizeBox=false, MaximizeBox=false, AutoScaleMode=AutoScaleMode.Font }) {
            var input=new NumericUpDown { Minimum=1, Maximum=MaxSeconds, Value=seconds, Left=174, Top=16, Width=88 };
            var ok=new Button { Text="OK", Left=102, Top=68, DialogResult=DialogResult.OK };
            var cancel=new Button { Text="Cancel", Left=187, Top=68, DialogResult=DialogResult.Cancel };
            dialog.Controls.Add(input);
            dialog.Controls.Add(new Label { Text="Seconds (1-"+MaxSeconds+")", Left=16, Top=19, AutoSize=true });
            dialog.Controls.Add(ok);
            dialog.Controls.Add(cancel);
            dialog.AcceptButton=ok;
            dialog.CancelButton=cancel;
            input.Select(0,input.Text.Length);
            if(dialog.ShowDialog(this)==DialogResult.OK) SetSeconds((int)input.Value);
        }
    }
    void StartCountdown() {
        // Keep the current copy's lifetime independent of subsequent menu changes.
        activeSeconds=seconds;
        age.Restart();
        timer.Start();
    }
    bool Copy(string text,uint before) {
        uint[] formats={
            RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"),
            RegisterClipboardFormat("CanIncludeInClipboardHistory"),
            RegisterClipboardFormat("CanUploadToCloudClipboard"),
            13 // CF_UNICODETEXT must be published last.
        };
        const int unicode=3;
        var blocks=new IntPtr[formats.Length];
        char[] chars=null;
        try {
            // Allocate all zero-initialized movable blocks before emptying the clipboard.
            for(int i=0;i<formats.Length;i++) {
                if(formats[i]==0) return false;
                int size=i==unicode ? (text.Length+1)*2 : 4;
                blocks[i]=GlobalAlloc(0x42,(UIntPtr)(uint)size);
                if(blocks[i]==IntPtr.Zero) return false;
            }
            IntPtr ptr=GlobalLock(blocks[unicode]);
            if(ptr==IntPtr.Zero) return false;
            try {
                // The original UI Automation string is immutable and cannot be wiped.
                chars=text.ToCharArray();
                try { Marshal.Copy(chars,0,ptr,chars.Length); }
                finally { Array.Clear(chars,0,chars.Length); }
            } finally { GlobalUnlock(blocks[unicode]); }

            if(!OpenClipboard(Handle)) return false;
            try {
                if(GetClipboardSequenceNumber()!=before || !EmptyClipboard()) return false;
                for(int i=0;i<formats.Length;i++) {
                    if(SetClipboardData(formats[i],blocks[i])==IntPtr.Zero) return false;
                    blocks[i]=IntPtr.Zero; // Ownership transferred to Windows.
                }
                StartCountdown();
                return true;
            } finally { CloseClipboard(); }
        } finally {
            if(chars!=null && blocks[unicode]!=IntPtr.Zero) {
                IntPtr ptr=GlobalLock(blocks[unicode]);
                if(ptr!=IntPtr.Zero) {
                    try { Marshal.Copy(chars,0,ptr,chars.Length); }
                    finally { GlobalUnlock(blocks[unicode]); }
                }
            }
            foreach(IntPtr block in blocks) if(block!=IntPtr.Zero) GlobalFree(block);
        }
    }
    void Check() {
        if(age.IsRunning) {
            if(!quitting && age.ElapsedMilliseconds<activeSeconds*1000L) return;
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
    bool FinishRequest(Stopwatch request) {
        // Only the current request can release the hotkey or publish a result.
        if(request!=pending) return false;
        pending=null;
        watchdog.Stop();
        if(quitting) return false;
        if(request.ElapsedMilliseconds<SelectionTimeout) return true;
        icon.ShowBalloonTip(3000,"kierukedo","Selection timed out. Do not paste. Try again.",ToolTipIcon.Warning);
        return false;
    }
    protected override void WndProc(ref Message m) {
        const int WM_QUERYENDSESSION=0x11, WM_ENDSESSION=0x16;
        if(m.Msg==WM_QUERYENDSESSION) {
            m.Result=new IntPtr(1);
            return;
        }
        if(m.Msg==WM_ENDSESSION) {
            if(m.WParam!=IntPtr.Zero) {
                quitting=true;
                Check();
            }
            m.Result=IntPtr.Zero;
            return;
        }
        if(m.Msg==0x312 && m.WParam.ToInt32()==1) {
            if(pending!=null || quitting) return;
            // UI Automation cannot reliably cancel a blocked provider.
            if(workers>=3) {
                icon.ShowBalloonTip(3000,"kierukedo","Selection is blocked. Wait or restart kierukedo.",ToolTipIcon.Warning);
                return;
            }
            workers++;
            IntPtr window=GetForegroundWindow();
            uint before=GetClipboardSequenceNumber();
            Stopwatch wait=pending=Stopwatch.StartNew();
            watchdog.Start();
            System.Threading.ThreadPool.QueueUserWorkItem(delegate(object state) {
                string s=null;
                try { s=Selection(); } catch(Exception) {}
                try {
                    BeginInvoke((Action)delegate {
                        workers--;
                        if(!FinishRequest(wait)) return;
                        if(s==String.Empty) {
                            if(notifyEmpty.Checked)
                                icon.ShowBalloonTip(2000,"kierukedo","No text selected. Clipboard unchanged.",ToolTipIcon.Info);
                            return;
                        }
                        if(s!=null && window==GetForegroundWindow() && Copy(s,before)) {
                            icon.Text="kierukedo - copied ("+activeSeconds+"s)";
                            System.Media.SystemSounds.Asterisk.Play();
                        } else {
                            System.Media.SystemSounds.Hand.Play();
                            icon.ShowBalloonTip(2000,"kierukedo","Copy failed. Do not paste. Select visible text and retry.",ToolTipIcon.Warning);
                        }
                    });
                } catch(InvalidOperationException) {}
            });
            return;
        }
        base.WndProc(ref m);
    }
    [STAThread] static void Main() {
        Application.EnableVisualStyles();
        string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "kierukedo","seconds.txt");
        bool created;
        using(var instance=new System.Threading.Mutex(false,@"Local\kierukedo.Tray",out created)) {
            if(!created) {
                MessageBox.Show("kierukedo is already running.","kierukedo");
                return;
            }
            using(CopyWindow w=new CopyWindow(path)) w.Run();
        }
    }
    void Run() {
        if(!RegisterHotKey(Handle,1,0x4003,0x43)) {
            MessageBox.Show("Ctrl+Alt+C is already in use or unavailable.","kierukedo");
            return;
        }
        try {
            icon.Icon=SystemIcons.Shield;
            icon.Text="kierukedo - ready";
            icon.ContextMenuStrip=menu;
            icon.Visible=true;
            icon.ShowBalloonTip(2000,"kierukedo","ready - Ctrl+Alt+C",ToolTipIcon.Info);
            Application.Run();
        } finally {
            UnregisterHotKey(Handle,1);
        }
    }
    protected override void Dispose(bool disposing) {
        if(disposing) {
            quitting=true;
            watchdog.Dispose();
            timer.Dispose();
            icon.Dispose();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }
}
