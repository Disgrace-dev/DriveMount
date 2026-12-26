using System;
using System.IO;
using System.Drawing;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class Tray : ApplicationContext {
    readonly NotifyIcon icon = new NotifyIcon();
    readonly Control dispatcher = new Control();
    readonly ToolStripMenuItem status = new ToolStripMenuItem();
    readonly ToolStripMenuItem open = new ToolStripMenuItem("Открыть в Проводнике");
    readonly ToolStripMenuItem stop = new ToolStripMenuItem("Отключить диск");
    readonly ToolStripMenuItem console = new ToolStripMenuItem("Консоль диска");
    readonly System.Windows.Forms.Timer startup = new System.Windows.Forms.Timer { Interval=600 };
    readonly string root = AppDomain.CurrentDomain.BaseDirectory;
    Process panel, session;
    string drive, profile, source, access, scope;
    Form logWindow;
    TextBox logText;
    readonly StringBuilder history=new StringBuilder();
    bool exiting, closing, ready;
    int attempts;
#if CHECK_TRAY
    int passes;
    const string mutexName=@"Local\DriveMount.Tray.test";
#else
    const string mutexName=@"Local\DriveMount.Tray.v2";
#endif
    const string title="Drive Mount";
    [DllImport("kernel32.dll")] static extern uint GetConsoleProcessList([Out] uint[] ids,uint count);
    [DllImport("kernel32.dll")] static extern bool AttachConsole(uint id);
    [DllImport("kernel32.dll")] static extern bool FreeConsole();
    [DllImport("kernel32.dll")] static extern bool GenerateConsoleCtrlEvent(uint type,uint id);
    [DllImport("kernel32.dll")] static extern bool SetConsoleCtrlHandler(IntPtr fn,bool add);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("kernel32.dll")] static extern uint GetLogicalDrives();

    [STAThread] static void Main(){
        Application.EnableVisualStyles();
        bool first;using(var mutex=new Mutex(true,mutexName,out first)){
            if(!first){Appearance.Ask("Открой Drive Mount через значок в трее.",title);return;}
            using(var t=new Tray()) Application.Run(t);
        }
    }
    Tray(){
        var h=dispatcher.Handle;
        icon.Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        var menu=new ContextMenuStrip();
        menu.Opening+=(s,e)=>Appearance.StyleMenu(menu);
        status.Enabled=false;
        menu.Items.Add(status);
        menu.Items.Add("Настройки",null,(s,e)=>Settings());
        menu.Items.Add(open);menu.Items.Add(console);menu.Items.Add(stop);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход",null,(s,e)=>{if(session==null)ExitThread();else Disconnect(true);});
        open.Click+=(s,e)=>Explore();
        console.Click+=(s,e)=>ShowLog();
        stop.Click+=(s,e)=>Disconnect(false);
        icon.ContextMenuStrip=menu;
        icon.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left)Settings();};
        startup.Tick+=(s,e)=>{
            if(session==null||session.HasExited){startup.Stop();return;}
            if((GetLogicalDrives() & (1u<<(drive[0]-'A')))!=0){
                ready=true;startup.Stop();UpdateState();Notify("Диск "+drive+": подключён. "+(access=="rw"?"Разрешены запись и удаление.":"Только чтение."));
            }else if(++attempts==40){
                startup.Interval=5000;
                Notify("Диск пока не готов. Открой консоль через меню в трее.");
            }
        };
        UpdateState();icon.Visible=true;
#if CHECK_TRAY
        var check=new System.Windows.Forms.Timer{Interval=300};
        int ticks=0;
        bool sent=false, verified=false;
        string demo=Environment.GetEnvironmentVariable("DRIVE_TEST_LETTER");
        check.Tick+=(s,e)=>{
            ticks++;
            if(panel==null&&passes==1&&ticks<70){Settings();return;}
            if(panel==null&&passes==2&&demo!=null){
                if(!sent){sent=true; Connect("mount lab "+demo+" game --root --read-only");return;}
                if(session!=null&&!session.HasExited){
                    if(!closing&&(ready||ticks>55)){
                        try{verified=File.ReadAllText(demo+@":\hello.txt")=="ok";}catch{}
                        session.Refresh();
                        verified=verified&&new DriveInfo(demo).VolumeLabel=="Фото и видео"&&session.MainWindowHandle==IntPtr.Zero&&scope=="root"&&access=="ro";
                        ShowLog();logWindow.Close();
                    }
                    if(ticks<70)return;
                }
                if(!verified || session!=null || Directory.Exists(demo+@":\"))passes=-1;
            }
            if(panel==null||ticks>70){
                check.Stop();
                Environment.ExitCode=panel==null?0:1;
                File.WriteAllText(Path.Combine(root,"tray-test.log"),"passes="+passes+" panelClosed="+(panel==null)+" mountRead="+verified+" trayMiB="+(Process.GetCurrentProcess().WorkingSet64/1048576.0).ToString("F1"));
                ExitThread();
            }
        };
        check.Start();
#endif
        var argv=Environment.GetCommandLineArgs();
        if(argv.Length==2&&argv[1]=="--background")return;
        if(argv.Length==2&&argv[1]=="--restore"){
            try{
                var saved=File.ReadAllLines(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DriveMount","panel.txt"));
                if(saved.Length==5 && Regex.IsMatch(saved[0],@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{1,47}\z")
                    && Regex.IsMatch(saved[1],@"\A[D-Z]:\z") && Regex.IsMatch(saved[2],@"\A(auto|game|fast)\z")
                    && (saved[3]=="ro"||saved[3]=="rw") && (saved[4]=="root"||saved[4]=="folder")){
                    Connect("mount "+saved[0]+" "+saved[1][0]+" "+saved[2]+(saved[4]=="root"?" --root":"")+(saved[3]=="ro"?" --read-only":""));
                    return;
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}
            Settings();
        }else if(argv.Length==5&&argv[1]=="--open-readonly"&&Regex.IsMatch(argv[2],@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{1,47}\z")&&Regex.IsMatch(argv[3],@"\A[D-Z]\z")&&Regex.IsMatch(argv[4],@"\A(auto|game|fast)\z")){
            string req="mount "+argv[2]+" "+argv[3]+" "+argv[4]+" --root --read-only";
            Connect(req);
        }else Settings();
    }
    void Notify(string msg){icon.ShowBalloonTip(4000,title,msg,ToolTipIcon.Info);}
    void UpdateState(){
        status.Text=session==null?"Диск отключён":drive+": "+(access=="rw"?"Чтение и запись":"Только чтение")+" · "+profile+" · "+(closing?"Отключение":ready?"Подключён":"Подключение");
        icon.Text=title+"  |  "+status.Text;
        open.Enabled=ready&&!closing;stop.Enabled=session!=null&&!closing;console.Enabled=session!=null&&!closing;
    }
    void Settings(){
        if(panel!=null){if(!panel.HasExited)SetForegroundWindow(panel.MainWindowHandle);return;}
        try{
            var info=new ProcessStartInfo(Path.Combine(root,"DrivePanel.exe"),session==null?"":drive+" "+profile+" "+(ready?"ready":"starting")+" "+source+" "+access+" "+scope){
                WorkingDirectory=root, UseShellExecute=false,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8
            };
#if CHECK_TRAY
            info.Arguments="--smoke";
#endif
            var p=Process.Start(info); panel=p;
            // Keep WPF and its graphics resources entirely in the short-lived panel process.
            ThreadPool.QueueUserWorkItem(delegate{
                string request=p.StandardOutput.ReadToEnd().Trim();p.WaitForExit();
                if(!dispatcher.IsDisposed)dispatcher.BeginInvoke((Action)delegate{
                    panel=null;p.Dispose();
                    if(logWindow!=null)Appearance.Paint(logWindow);
#if CHECK_TRAY
                    if(request=="smoke")passes++;
                    return;
#else
                    if(request=="disconnect")Disconnect(false);
                    else if(request=="open")Explore();
                    else if(request.Length>0 && session==null)Connect(request);
#endif
                });
            });
        }catch(Exception e){Appearance.Ask(e.Message,title);}
    }
    void Connect(string request){
        var m=Regex.Match(request,@"\A(?:demo|mount [a-zA-Z0-9][a-zA-Z0-9_-]{1,47}) ([D-Z]) (auto|game|fast)( --root)?( --read-only)?\z");
        if(!m.Success){Notify("Некорректные параметры диска.");return;}
        try{
            drive=m.Groups[1].Value;profile=m.Groups[2].Value;source=request.StartsWith("demo")?"-":request.Split(' ')[1];scope=m.Groups[3].Success?"root":"folder";access=m.Groups[4].Success?"ro":"rw";
            var info=new ProcessStartInfo(Path.Combine(root,"drive-mount.exe"),request){
                WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
                RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
            };
            info.EnvironmentVariables["DRIVE_MOUNT_BATCH"]="1";
            history.Clear();
            var child=Process.Start(info);
            child.OutputDataReceived+=Log;
            child.ErrorDataReceived+=Log;
            session=child;ready=false;closing=false;attempts=0;
            child.Exited+=(s,e)=>dispatcher.BeginInvoke((Action)delegate{
                if(session!=child)return;
                startup.Stop();
                bool failed=child.ExitCode!=0&&!closing;
                session=null;child.Dispose();
                if(logWindow!=null)logWindow.Close();ready=false;closing=false;
                UpdateState();
                if(exiting)ExitThread();
                else Notify(failed?"Диск не подключён. Проверь настройки и доступ к хранилищу.":"Диск отключён.");
            });
            child.BeginOutputReadLine();child.BeginErrorReadLine();
            child.EnableRaisingEvents=true;
            UpdateState();startup.Interval=600;startup.Start();
        }catch(Exception e){Appearance.Ask(e.Message,title);}
    }
    void Explore(){
        if(ready&&session!=null&&!session.HasExited)Process.Start(new ProcessStartInfo(drive+@":\"){UseShellExecute=true});
    }
    void Disconnect(bool exit){
        if(session==null||closing)return;
        if(access=="rw"&&!Appearance.Ask("Закрой файлы и проверь загрузку в облаке. Отключить "+drive+":?",title,true))return;
        if(ControlSession()){exiting=exit;closing=true;startup.Stop();UpdateState();}
    }
    void Log(object sender,DataReceivedEventArgs e){
        if(e.Data==null||dispatcher.IsDisposed)return;
        string line=e.Data+Environment.NewLine;
        dispatcher.BeginInvoke((Action)delegate{
            if(sender!=session)return;
            history.Append(line);
            if(history.Length>32768)history.Remove(0,history.Length-24576);
            if(logWindow!=null)DisplayLog();
        });
    }
    void DisplayLog(){
        logText.Text=history.ToString();
        logText.SelectionStart=logText.TextLength;logText.ScrollToCaret();
    }
    void ShowLog(){
        if(session==null)return;
        if(logWindow==null){
            logWindow=new Form{Text="Консоль диска "+drive+":    ·    Закрыть для отключения",Size=new Size(740,400),StartPosition=FormStartPosition.CenterScreen,Icon=icon.Icon};
            logText=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BackColor=Color.FromArgb(17,25,36),ForeColor=Color.White,Font=new Font("Consolas",10)};
            var hide=new Button{Text="Скрыть и оставить диск подключённым",Dock=DockStyle.Bottom,Height=40};
            hide.Click+=(s,e)=>logWindow.Hide();
            logWindow.Activated+=(s,e)=>Appearance.Paint(logWindow);
            logWindow.Controls.Add(logText);logWindow.Controls.Add(hide);
            logWindow.FormClosing+=(s,e)=>{
                if(session!=null&&e.CloseReason==CloseReason.UserClosing){
                    e.Cancel=true;
                    if(!closing)Disconnect(false);
                }
            };
            logWindow.FormClosed+=(s,e)=>{logWindow=null;logText=null;};
            DisplayLog();
        }
#if CHECK_TRAY
        logWindow.ShowInTaskbar=false;logWindow.Opacity=0;
#endif
        Appearance.Paint(logWindow);
        logWindow.Show();logWindow.WindowState=FormWindowState.Normal;logWindow.Activate();
    }
    bool ControlSession(){
        // Only the dedicated console launched by this tray process is targeted.
        bool ok=false;
        if(session!=null&&!session.HasExited&&AttachConsole((uint)session.Id)){
            try{
                {
                    uint[] pids=new uint[16];
                    uint n=GetConsoleProcessList(pids,(uint)pids.Length);
                    bool isolated=n>0&&n<=pids.Length;
                    bool found=false;
                    try{
                        for(int i=0;isolated&&i<n;i++){
                            if(pids[i]==session.Id){found=true;continue;}
                            if(pids[i]==Process.GetCurrentProcess().Id)continue;
                            using(var peer=Process.GetProcessById((int)pids[i])){
                                if(!peer.ProcessName.Equals("rclone",StringComparison.OrdinalIgnoreCase))isolated=false;
                            }
                        }
                    }catch{isolated=false;}
                    if(isolated&&found)ok=SetConsoleCtrlHandler(IntPtr.Zero,true)&&GenerateConsoleCtrlEvent(0,0);
                }

            }finally{FreeConsole();}
        }
        if(!ok)Notify("Не удалось отключить диск. Проверь журнал и повтори попытку.");
        return ok;
    }
    protected override void ExitThreadCore(){
        if(panel!=null&&!panel.HasExited)panel.CloseMainWindow();
        startup.Dispose();icon.Visible=false;icon.Dispose();dispatcher.Dispose();
        base.ExitThreadCore();
    }
}
