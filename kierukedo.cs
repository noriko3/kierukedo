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

    Icon trayIcon;
    readonly NotifyIcon icon = new NotifyIcon();
    readonly Timer timer = new Timer { Interval = 150 };
    readonly Stopwatch age = new Stopwatch();
    const int SelectionTimeout=3000;
    readonly Timer watchdog=new Timer { Interval=SelectionTimeout };
    Stopwatch pending;
    int workers;
    bool quitting, exitRetryBudgetUsed;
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
        } catch(UnauthorizedAccessException) {
        } catch(System.Security.SecurityException) {}

        foreach(int preset in new int[] {5,10,15,30,60}) {
            var item=new ToolStripMenuItem(preset+" s") { Tag=preset };
            item.Click+=delegate { SetSeconds((int)item.Tag); };
            delayMenu.DropDownItems.Add(item);
        }
        customItem.Click+=delegate { ChooseSeconds(); };
        delayMenu.DropDownItems.Add(customItem);
        menu.Items.Add(delayMenu);
        menu.Items.Add(notifyEmpty);
        menu.Items.Add("Clear temporary copy and exit",null,delegate { RequestExit(); });
        timer.Tick+=delegate { Check(); };
        watchdog.Tick+=delegate { CheckDeadline(); };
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
            SaveSeconds();
        } catch(Exception ex) {
            if(!(ex is IOException || ex is UnauthorizedAccessException ||
                 ex is System.Security.SecurityException || ex is NotSupportedException ||
                 ex is ArgumentException)) throw;
            WarnSaveFailed();
        }
    }
    void SaveSeconds() {
        string folder=Path.GetDirectoryName(settingsPath);
        Directory.CreateDirectory(folder);
        // Publish only a fully written file, on the same volume as the target.
        string temp=Path.Combine(folder,Path.GetRandomFileName());
        bool created=false;
        try {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                created=true;
                using(var writer=new StreamWriter(stream)) writer.Write(seconds);
            }
            if(File.Exists(settingsPath)) File.Replace(temp,settingsPath,null);
            else File.Move(temp,settingsPath);
            created=false;
        } finally {
            if(created) File.Delete(temp);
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
    bool OpenForCopy(IntPtr window) {
        for(int attempt=0;attempt<3;attempt++) {
            if(attempt>0) System.Threading.Thread.Sleep(10);
            if(window!=GetForegroundWindow()) return false;
            if(OpenClipboard(Handle)) return true;
        }
        return false;
    }
    bool Copy(string text,uint before,IntPtr window) {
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

            if(!OpenForCopy(window)) return false;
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
    bool TryClear(out string status) {
        if(!OpenClipboard(Handle)) {
            status="clipboard busy, retrying";
            return false;
        }
        try {
            // Recheck ownership under the lock on every attempt.
            if(GetClipboardOwner()!=Handle) {
                status="owner changed, skipped";
            } else if(!EmptyClipboard()) {
                status="clear failed, retrying";
                return false;
            } else {
                status="cleared";
            }
        } finally { CloseClipboard(); }
        age.Reset();
        return true;
    }
    void Check() {
        if(!age.IsRunning || (!quitting && age.ElapsedMilliseconds<activeSeconds*1000L)) return;
        string status;
        bool done=TryClear(out status);
        icon.Text="kierukedo - "+status;
        if(done) timer.Stop();
    }
    void RequestExit() {
        if(quitting) return;
        // A selection started before Exit must not publish after cancellation.
        pending=null;
        watchdog.Stop();
        ClearOnExit();
        if(!age.IsRunning || ConfirmExit()) {
            Application.ExitThread();
            return;
        }
        // The timer can still clear the copy while the dialog is open.
        quitting=false;
        exitRetryBudgetUsed=false;
        if(age.IsRunning) {
            icon.Text="kierukedo - clear pending";
            timer.Start();
        }
    }
    bool ConfirmExit() {
        // Keep Japanese text independent of the system code page used by csc.
        const string warning="\u30af\u30ea\u30c3\u30d7\u30dc\u30fc\u30c9\u3092\u6d88\u53bb\u3067\u304d\u307e\u305b\u3093\u3067\u3057\u305f\u3002\n"+
            "\u30b3\u30d4\u30fc\u3057\u305f\u5185\u5bb9\u304c\u6b8b\u3063\u3066\u3044\u308b\u53ef\u80fd\u6027\u304c\u3042\u308a\u307e\u3059\u3002\n"+
            "\u3053\u306e\u307e\u307e\u7d42\u4e86\u3057\u307e\u3059\u304b\uff1f";
        return MessageBox.Show(this,warning,"kierukedo",MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    }
    void ClearOnExit() {
        quitting=true;
        if(!age.IsRunning || !IsHandleCreated) return;
        // Only the first exit path waits. Later paths still get one immediate
        // attempt if the clipboard was busy and the copy is still pending.
        int budgetMs=exitRetryBudgetUsed ? 0 : 950;
        exitRetryBudgetUsed=true;
        Stopwatch elapsed=Stopwatch.StartNew();
        string ignored;
        while(!TryClear(out ignored)) {
            if(elapsed.ElapsedMilliseconds>=budgetMs) break;
            System.Threading.Thread.Sleep(40);
        }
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
    void CheckDeadline() {
        watchdog.Stop();
        if(pending==null || quitting) return;
        long remaining=SelectionTimeout-pending.ElapsedMilliseconds;
        if(remaining<=0) {
            FinishRequest(pending);
            return;
        }
        // An early tick should only wait out the remainder, not another 3 seconds.
        watchdog.Interval=(int)remaining;
        watchdog.Start();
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
                ClearOnExit();
                Application.ExitThread();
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
            watchdog.Interval=SelectionTimeout;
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
                        if(s!=null && Copy(s,before,window)) {
                            icon.Text="kierukedo - copied ("+activeSeconds+"s)";
                            System.Media.SystemSounds.Asterisk.Play();
                        } else {
                            System.Media.SystemSounds.Hand.Play();
                            icon.ShowBalloonTip(2000,"kierukedo","Copy failed. Clipboard may be empty or unchanged. Do not paste. Retry.",ToolTipIcon.Warning);
                        }
                    });
                } catch(InvalidOperationException) {}
            });
            return;
        }
        base.WndProc(ref m);
    }
    [STAThread] static void Main() {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();
        string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "kierukedo","seconds.txt");
        bool created;
        using(var instance=new System.Threading.Mutex(false,@"Local\kierukedo.Tray",out created)) {
            if(!created) {
                MessageBox.Show("kierukedo is already running.","kierukedo");
                return;
            }
            try {
                using(CopyWindow w=new CopyWindow(path)) w.Run();
            } catch(Exception) {
                MessageBox.Show("Unexpected error. Check the clipboard before pasting.","kierukedo",
                    MessageBoxButtons.OK,MessageBoxIcon.Error);
                Environment.ExitCode=1;
            }
        }
    }
    void SetTrayIcon() {
        try {
            trayIcon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        } catch(Exception) {
            trayIcon=null;
        }
        // Only the extracted icon is ours to dispose. The shield is shared.
        icon.Icon=trayIcon ?? SystemIcons.Shield;
    }
    void Run() {
        if(!RegisterHotKey(Handle,1,0x4003,0x43)) {
            MessageBox.Show("Ctrl+Alt+C is already in use or unavailable.","kierukedo");
            return;
        }
        try {
            SetTrayIcon();
            icon.Text="kierukedo - ready";
            icon.ContextMenuStrip=menu;
            icon.Visible=true;
            icon.ShowBalloonTip(2000,"kierukedo","ready - Ctrl+Alt+C",ToolTipIcon.Info);
            Application.Run();
        } finally {
            ClearOnExit();
            if(IsHandleCreated) UnregisterHotKey(Handle,1);
        }
    }
    protected override void Dispose(bool disposing) {
        if(disposing) {
            ClearOnExit();
            watchdog.Dispose();
            timer.Dispose();
            icon.Dispose();
            if(trayIcon!=null) trayIcon.Dispose();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }
}
