using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;

internal class PanelWindow {
    readonly Window win;
    readonly string root = AppDomain.CurrentDomain.BaseDirectory;
    readonly string storage = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA"),"DriveMount");
    readonly string[] args;
    readonly ComboBox remote, drive;
    readonly CheckBox readOnly,whole;
    bool useRoot {get{return whole.IsChecked==true&&(mounted||name!="");}}
    bool busy, driver, installed;
    bool mounted {get{return args.Length>=3;}}
    string name {get{return remote.SelectedIndex>0?(string)remote.SelectedItem:"";}}
    string profile {get{return Get<RadioButton>("Game").IsChecked==true?"game":Get<RadioButton>("Fast").IsChecked==true?"fast":"auto";}}
    T Get<T>(string id) where T:class{return (T)win.FindName(id);}
    Button B(string id){return Get<Button>(id);}
    TextBlock T(string id){return Get<TextBlock>(id);}
    string cli {get{return Path.Combine(root,"drive-mount.exe");}}
    string preferences {get{return Path.Combine(storage,"panel.txt");}}
    [DllImport("kernel32.dll")] static extern uint GetLogicalDrives();
    [STAThread] static void Main(string[] args){
        try{
            var app=new Application();
            var ui=new PanelWindow(args);
            if(args.Length==2&&args[0]=="--preview"){
                ui.Preview(args[1]);return;
            }
            app.Run(ui.win);
        }catch(Exception e){if(args.Length==2){File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"preview-error.log"),e.ToString());}else Appearance.Ask(e.Message,"Drive Mount");Environment.ExitCode=1;}
    }
    PanelWindow(string[] flags){
        args=flags;
        using(var input=typeof(PanelWindow).Assembly.GetManifestResourceStream("Panel.xaml"))
            win=(Window)XamlReader.Load(input);
        win.Height=Math.Min(win.Height,SystemParameters.WorkArea.Height-20);
        remote=Get<ComboBox>("Remote");drive=Get<ComboBox>("Drive");readOnly=Get<CheckBox>("ReadOnly");
        ConfigureStartup();
        whole=Get<CheckBox>("Whole");
        whole.Checked+=ScopeChanged;whole.Unchecked+=ScopeChanged;
        remote.SelectionChanged+=(s,e)=>{if(!busy){readOnly.IsChecked=true;whole.IsChecked=false;}Update();};
        drive.SelectionChanged+=(s,e)=>Update();
        B("Driver").Click+=(s,e)=>Link("https://winfsp.dev/");
        Get<Hyperlink>("Credits").Click+=(s,e)=>Link("https://github.com/winfsp/winfsp");
        Get<Hyperlink>("Docs").Click+=(s,e)=>Link(Path.Combine(root,"README.md"));
        B("Connect").Click+=(s,e)=>Connect();
        var entry=Get<TextBox>("Account");
        var menu=new ContextMenu();
        menu.SetResourceReference(Control.BackgroundProperty,"CFFFFFF");
        menu.SetResourceReference(Control.ForegroundProperty,"C192638");
        menu.SetResourceReference(Control.BorderBrushProperty,"CD9E1EA");
        foreach(var cmd in new[]{System.Windows.Input.ApplicationCommands.Cut,System.Windows.Input.ApplicationCommands.Copy,System.Windows.Input.ApplicationCommands.Paste,System.Windows.Input.ApplicationCommands.SelectAll}){
            var action=new MenuItem{Header=cmd.Name=="Cut"?"Вырезать":cmd.Name=="Copy"?"Копировать":cmd.Name=="Paste"?"Вставить":"Выделить всё",Command=cmd,CommandTarget=entry};
            action.SetResourceReference(Control.ForegroundProperty,"C192638");
            menu.Items.Add(action);
        }
        entry.ContextMenu=menu;
        var provider=Get<ComboBox>("Provider");
        foreach(string value in new[]{"Яндекс Диск","Google Диск","Dropbox"})provider.Items.Add(value);
        provider.SelectedIndex=0;
        B("Setup").Click+=(s,e)=>Wizard(true);
        B("Back").Click+=(s,e)=>{
            if(!busy){Wizard(false);return;}
            if(login==null)return;
            B("Back").IsEnabled=false;
            try{login.StandardInput.Close();}catch(IOException){}
        };
        B("Login").Click+=async(s,e)=>await Setup();
        win.SourceInitialized+=(s,e)=>Caption();
        try{Theme(File.Exists(themePath)&&File.ReadAllText(themePath).Trim()=="dark");}catch{Theme(false);}
        B("Theme").Click+=(s,e)=>{
            Theme(!dark);
            try{Directory.CreateDirectory(storage);File.WriteAllText(themePath,dark?"dark":"light");}
            catch{Appearance.Ask("Не удалось сохранить тему для следующего запуска.");}
        };
        B("Refresh").Click+=async(s,e)=>{if(mounted)Reply("open");else await Refresh();};
        B("Speed").Click+=async(s,e)=>await Probe(true);
        B("Check").Click+=async(s,e)=>await Probe(false);
        win.Loaded+=async(s,e)=>{
            await Refresh();
#if CHECK_TRAY
            if(args.Length==1&&args[0]=="--smoke"){
                bool restored=dark;
                var startup=Get<CheckBox>("Startup");
                bool startupOK=false;
                try{
                    startup.IsChecked=true;
                    startup.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    using(var values=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(testKey))
                        startupOK=values!=null&&(values.GetValue("DriveMount") as string)==("\""+Path.Combine(root,"DriveMount.exe")+"\" --background");
                    startup.IsChecked=false;
                    startup.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    using(var values=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(testKey))
                        startupOK=startupOK&&values.GetValue("DriveMount")==null;
                }finally{Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(testKey,false);}
                B("Theme").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Wizard(true);
                Get<TextBox>("Account").Text="LAB";
                await Setup();
                bool duplicate=T("CloudStatus").Text.Contains("уже занято");
                Wizard(false);
                File.WriteAllText(Path.Combine(root,"panel-test.log"),"startup="+startupOK+" restored="+restored+" duplicate="+duplicate+" rclone="+installed+" drives="+drive.Items.Count+" source="+remote.Text+" ready="+B("Connect").IsEnabled);
                Reply("smoke");
            }
#endif
        };
#if CHECK_TRAY
        if(args.Length==1&&args[0]=="--smoke"){win.ShowInTaskbar=false;win.Opacity=0;win.ShowActivated=false;}

#endif
        win.Closing+=(s,e)=>{if(busy){e.Cancel=true;T("Detail").Text="Дождись завершения текущей операции."; }};
    }
    void Link(string path){
        try{Process.Start(new ProcessStartInfo(path){UseShellExecute=true});}
        catch(Exception e){Appearance.Ask(e.Message);}
    }
    void Reply(string cmd){
        using(var stream=Console.OpenStandardOutput()){
            var bytes=Encoding.UTF8.GetBytes(cmd);
            stream.Write(bytes,0,bytes.Length);
        }
        win.Close();
    }
#if CHECK_TRAY
    string testKey;
#endif
    void ConfigureStartup(){
        var toggle=Get<CheckBox>("Startup");
        string command="\""+Path.Combine(root,"DriveMount.exe")+"\" --background";
#if CHECK_TRAY
        string key=testKey=@"Software\DriveMount-Check-"+Guid.NewGuid().ToString("N");
#else
        string key=@"Software\Microsoft\Windows\CurrentVersion\Run";
#endif
        try{
            using(var values=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key))
                toggle.IsChecked=values!=null&&String.Equals(values.GetValue("DriveMount") as string,command,StringComparison.OrdinalIgnoreCase);
        }catch{toggle.IsEnabled=false;return;}
        toggle.Click+=(s,e)=>{
            bool enabled=toggle.IsChecked==true;
            try{
                using(var values=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(key)){
                    if(enabled)values.SetValue("DriveMount",command);
                    else if(String.Equals(values.GetValue("DriveMount") as string,command,StringComparison.OrdinalIgnoreCase))
                        values.DeleteValue("DriveMount",false);
                }
            }catch{
                toggle.IsChecked=!enabled;
                Appearance.Ask("Не удалось изменить автозапуск для текущего пользователя Windows.");
            }
        };
    }
    void ScopeChanged(object sender,RoutedEventArgs e){
        if(!busy)readOnly.IsChecked=true;
        Update();
    }
    void Update(){
        bool edit=!busy&&!mounted;
        bool cloud=mounted?args.Length>3&&args[3]!="-":name.Length!=0;
        T("TitleDrive").Text=drive.SelectedItem==null?"Нет свободной буквы":"Диск "+drive.SelectedItem;
        whole.Visibility=cloud?Visibility.Visible:Visibility.Collapsed;
        whole.IsEnabled=edit&&cloud;
        T("Summary").Text=cloud?(useRoot?"Все папки и файлы облака. Проводник показывает свободное место во всём аккаунте.":"Видна только папка DriveMount. Занятое место в Проводнике учитывает всё облако."):"Тестовая папка на этом компьютере. Можно работать без облака.";
        B("Connect").IsEnabled=!busy&&(mounted||(driver&&installed&&drive.SelectedIndex>=0));
        B("Setup").IsEnabled=edit&&installed;
        B("Refresh").IsEnabled=!busy&&(!mounted||args[2]=="ready");
        B("Speed").IsEnabled=B("Check").IsEnabled=edit&&cloud&&installed;
        drive.IsEnabled=remote.IsEnabled=readOnly.IsEnabled=edit;
        foreach(var mode in new[]{"Auto","Game","Fast"})Get<RadioButton>(mode).IsEnabled=edit;
    }
    Process login;
    async Task Login(string command){
        var info=new ProcessStartInfo(cli,command){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root,
            RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        info.EnvironmentVariables["DRIVE_MOUNT_BATCH"]="1";
        info.EnvironmentVariables["DRIVE_MOUNT_LOGIN_PIPE"]="1";
        using(var p=Process.Start(info)){
            login=p;
            B("Back").Content="Отменить вход";B("Back").IsEnabled=true;
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
            var elapsed=Stopwatch.StartNew();
            Action waiting=()=>{
                int left=Math.Max(0,600-(int)elapsed.Elapsed.TotalSeconds);
                T("CloudStatus").Text="Ожидаем ответ браузера на 127.0.0.1:53682. Осталось "+(left/60)+":"+(left%60).ToString("00")+". Оставь это окно открытым.";
            };
            timer.Tick+=(s,e)=>waiting();
            try{
                var errors=p.StandardError.ReadToEndAsync();
                string line;
                while((line=await p.StandardOutput.ReadLineAsync())!=null){
                    if(line=="AUTH_WAIT"){waiting();timer.Start();}
                    if(line=="AUTH_RECEIVED"){
                        timer.Stop();B("Back").IsEnabled=false;
                        T("CloudStatus").Text="Ответ браузера получен. Завершаем вход в облако…";
                    }
                }
                await Task.Run(()=>p.WaitForExit());
                string message=(await errors).Trim();
                if(p.ExitCode!=0)throw new IOException(message.Length==0?"Не удалось завершить вход. Повтори попытку.":message);
            }finally{
                timer.Stop();login=null;
                B("Back").Content="Назад";B("Back").IsEnabled=false;
            }
        }
    }
    async Task<string> Run(string command){
        var info=new ProcessStartInfo(cli,command){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root,
            RedirectStandardError=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        info.EnvironmentVariables["DRIVE_MOUNT_BATCH"]="1";
        using(var p=Process.Start(info)){
            var output=p.StandardOutput.ReadToEndAsync();
            var errors=p.StandardError.ReadToEndAsync();
            await Task.Run(()=>p.WaitForExit());
            string stdout=await output,stderr=await errors;
            if(p.ExitCode!=0)throw new IOException(stderr.Trim().Length>0?stderr.Trim():"Ошибка запуска. Проверь rclone.");
            return stdout;
        }
    }
    void Message(string heading,string detail){
        T("Health").Text=heading;
        T("Detail").Text=detail.Length>360?detail.Substring(0,357)+"…":detail;
    }
    async Task Refresh(){
        busy=true;Update();
        try{
            if(mounted){
                T("State").Text=args[2]=="ready"?"ДИСК ПОДКЛЮЧЁН":"ПОДКЛЮЧЕНИЕ";
                drive.Items.Add(args[0]+":");drive.SelectedIndex=0;
                remote.Items.Add(args.Length>3&&args[3]!="-"?args[3]:"Локальное демо");remote.SelectedIndex=0;
                whole.IsChecked=args.Length>5&&args[5]=="root";
                readOnly.IsChecked=args.Length>4&&args[4]=="ro";
                Get<RadioButton>(args[1]=="game"?"Game":args[1]=="fast"?"Fast":"Auto").IsChecked=true;
                B("Refresh").Content="Открыть";B("Connect").Content="Отключить";
                B("Check").Visibility=B("Speed").Visibility=Visibility.Collapsed;
                B("Driver").Visibility=Visibility.Collapsed;
                Message("Перед отключением","Закрой файлы и убедись, что изменения появились в облаке. Не очищай кэш вручную.");
                return;
            }
            var prev=File.Exists(preferences)?File.ReadAllLines(preferences):new string[0];
            string prefer=remote.SelectedIndex>=0?name:prev.ElementAtOrDefault(0);
            string letter=drive.SelectedItem as string??prev.ElementAtOrDefault(1)??"G:";
            if(remote.Items.Count==0&&prev.Length>=4){
                Get<RadioButton>(prev[2]=="game"?"Game":prev[2]=="fast"?"Fast":"Auto").IsChecked=true;
                whole.IsChecked=prev.ElementAtOrDefault(4)=="root";
                readOnly.IsChecked=prev[3]!="rw";
            }
            drive.Items.Clear();remote.Items.Clear();
            uint occupied=GetLogicalDrives();
            for(char c='D';c<='Z';c++)if((occupied&(1u<<(c-'A')))==0)drive.Items.Add(c+":");
            if(drive.Items.Count>0)drive.SelectedIndex=Math.Max(0,drive.Items.IndexOf(letter));
            remote.Items.Add("Локальное демо");remote.SelectedIndex=0;
            Message("Проверяю компоненты…","Список подключений хранится на этом ПК.");
            driver=installed=false;
            var info=await Run("doctor");
            installed=info.Contains("rclone v");
            driver=info.Contains("WinFsp: DLL");
            string list=await Run("list");
            foreach(string item in list.Split('\n')){
                var match=Regex.Match(item.Trim(),@"^([a-zA-Z0-9][a-zA-Z0-9_-]{1,47}):$");
                if(match.Success)remote.Items.Add(match.Groups[1].Value);
            }
            remote.SelectedIndex=string.IsNullOrEmpty(prefer)?0:Math.Max(0,remote.Items.IndexOf(prefer));
            Ready();
        }catch(Exception e){Message("Ошибка диагностики",e.Message);}
        finally{busy=false;Update();}
    }
    void Ready(){
        B("Driver").Visibility=driver?Visibility.Collapsed:Visibility.Visible;
        Message(driver?"WinFsp и rclone готовы":"Нужен драйвер WinFsp",driver?"Выбери хранилище и режим. Консоль доступна через меню в трее.":"Запусти установщик WinFsp (.msi). После установки нажми «Обновить».");
    }
    bool dark;
    string themePath {get{return Path.Combine(storage,"theme.txt");}}
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h,int attr,ref int value,int size);
    void Caption(){
        var h=new System.Windows.Interop.WindowInteropHelper(win).Handle;
        int value=dark?1:0;
        if(h!=IntPtr.Zero)DwmSetWindowAttribute(h,20,ref value,4);
    }
    void Theme(bool night){
        dark=night;
        string[] light={"192638","223854","586980","F4F6FA","E4EBF3","D9E1EA","FFFFFF","52637B","E3F6F2","0B8879","008374","495C73","215D79"};
        string[] colors={"EDF4FB","DDE9FB","A5B8CD","111924","26364B","35485F","1C2839","B2C3D7","133D40","43D7BD","50E0C2","B8C9DD","7CDECF"};
        for(int i=0;i<light.Length;i++)
            Application.Current.Resources["C"+light[i]]=win.Resources["C"+light[i]]=new SolidColorBrush((Color)ColorConverter.ConvertFromString("#"+(dark?colors[i]:light[i])));
        B("Theme").Content=dark?"☀   Светлая тема":"☾   Тёмная тема";
        Caption();
    }
    void Wizard(bool show){
        Get<StackPanel>("Dashboard").Visibility=B("Setup").Visibility=show?Visibility.Collapsed:Visibility.Visible;
        Get<StackPanel>("Wizard").Visibility=show?Visibility.Visible:Visibility.Collapsed;
        T("CloudStatus").Text="";
        ((ScrollViewer)win.Content).ScrollToTop();
        if(show){
            int n=1;
            while(remote.Items.Cast<string>().Contains("disk"+n,StringComparer.OrdinalIgnoreCase))n++;
            Get<TextBox>("Account").Text="disk"+n;
        }
    }
    async Task Setup(){
        string id=Get<TextBox>("Account").Text.Trim();
        if(!Regex.IsMatch(id,@"^[a-zA-Z0-9][a-zA-Z0-9_-]{1,47}$")){
            T("CloudStatus").Text="Начни имя с латинской буквы или цифры. Например, disk1.";return;
        }
        var provider=Get<ComboBox>("Provider");
        string backend=new[]{"yandex","drive","dropbox"}[provider.SelectedIndex];
        busy=true;
        B("Back").IsEnabled=B("Login").IsEnabled=provider.IsEnabled=Get<TextBox>("Account").IsEnabled=false;
        T("CloudStatus").Text="Запускаем локальный обработчик входа…";
        try{
            await Login("add "+id+" "+backend);
            await Refresh();
            Wizard(false);
            if(remote.Items.Contains(id)){
                remote.SelectedItem=id;
                readOnly.IsChecked=true;
                Message("Облако добавлено","Нажми «Проверить», чтобы открыть или создать папку DriveMount.");
            }
        }catch(Exception e){T("CloudStatus").Text=e.Message;}
        finally{
            B("Back").IsEnabled=B("Login").IsEnabled=provider.IsEnabled=Get<TextBox>("Account").IsEnabled=true;
            busy=false;Update();
        }
    }
    async Task Probe(bool speed){
        string id=name;
        if(!Regex.IsMatch(id,@"^[a-zA-Z0-9][a-zA-Z0-9_-]{1,47}$"))return;
        if(speed&&!Appearance.Ask("В "+id+":DriveMount будет записан тестовый файл 8 МиБ. Программа скачает его, сверит содержимое и удалит только этот файл. Возможен расход квоты. Продолжить?","Проверка скорости",true))return;
        busy=true;Update();
        try{
            Message("Проверяю "+id,"Ожидание ответа хранилища…");
            string result=null;
            try{result=await Run((speed?"speed ":"check ")+id+(!speed&&useRoot?" --root":""));}
            catch(Exception e){
                if(speed||useRoot||!Appearance.Ask("Папка недоступна. Если это первое подключение, создать папку DriveMount в "+id+"?","Проверка",true)){Message("Проверка не прошла",e.Message);return;}
            }
            if(result==null){
                await Run("init "+id);
                result=await Run("check "+id);
            }
            Message(speed?"Скорость с учётом задержки":"Ответ получен",result.Trim().Split('\n').Last());
        }catch(Exception e){Message("Ошибка проверки",e.Message);}
        finally{busy=false;Update();}
    }
    void Connect(){
        if(mounted){Reply("disconnect");return;}
        string target=name==""?"demo":"mount "+name;
        string access=readOnly.IsChecked==true?"ro":"rw";
        if(useRoot&&access=="rw"&&!Appearance.Ask("Изменения и удаления будут применяться ко всему облаку. Разрешить запись?","Всё облако",true))return;
        try{Directory.CreateDirectory(storage);File.WriteAllLines(preferences,new[]{name,(string)drive.SelectedItem,profile,access,useRoot?"root":"folder"});}
        catch(Exception e){Message("Не удалось сохранить выбор",e.Message);return;}
        Reply(target+" "+drive.SelectedItem.ToString()[0]+" "+profile+(useRoot?" --root":"")+(access=="ro"?" --read-only":""));
    }
    void Preview(string file){
        remote.Items.Add("Локальное демо");remote.Items.Add("MyCloud");remote.SelectedIndex=1;whole.IsChecked=true;
        drive.Items.Add("G:");drive.SelectedIndex=0;
        installed=driver=true;Update();Ready();
        Get<CheckBox>("Startup").IsChecked=false;
        Theme(file.Contains("dark"));
        if(file.Contains("wizard"))Wizard(true);
        var el=(FrameworkElement)win.Content;
        Size size=new Size(658,651);
        el.Measure(size);el.Arrange(new Rect(size));el.UpdateLayout();
        var bitmap=new RenderTargetBitmap(658,651,96,96,PixelFormats.Pbgra32);
        bitmap.Render(el);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using(var output=File.Create(file))encoder.Save(output);
    }
}
