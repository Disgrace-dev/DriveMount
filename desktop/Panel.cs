using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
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
    readonly CheckBox readOnly;
    readonly ComboBox scope;
    bool useRoot {get{return pooled||scope.SelectedIndex==1&&(mounted||name!="");}}
    bool busy, driver, installed;
    bool mounted {get{return args.Length>=3;}}
    string name {get{return remote.SelectedIndex>0&&remote.SelectedIndex<=idsByIndex.Count?idsByIndex[remote.SelectedIndex-1]:"";}}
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
        scope=Get<ComboBox>("Scope");
        scope.Items.Add("Только папка DriveMount");
        scope.Items.Add("Все файлы аккаунта");
        scope.SelectedIndex=0;
        scope.SelectionChanged+=ScopeChanged;
        B("Rename").Click+=(s,e)=>RenameView(true);
        B("RenameCancel").Click+=(s,e)=>RenameView(false);
        B("RenameSave").Click+=(s,e)=>SaveLabel();
        B("Forget").Click+=async(s,e)=>await Forget();
        B("Space").Click+=async(s,e)=>await Space();
        remote.SelectionChanged+=(s,e)=>{if(!busy){readOnly.IsChecked=true;scope.SelectedIndex=0;Ready();}Update();};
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
        foreach(string value in new[]{"Яндекс Диск","Google Диск","Dropbox","Microsoft OneDrive","Box","pCloud"})provider.Items.Add(value);
        provider.SelectionChanged+=(s,e)=>ResetGoogle();
        B("Guide").Click+=(s,e)=>{
            var steps=Get<StackPanel>("Steps");
            steps.Visibility=steps.IsVisible?Visibility.Collapsed:Visibility.Visible;
        };
        B("EnableApi").Click+=(s,e)=>Link("https://console.cloud.google.com/apis/library/drive.googleapis.com");
        B("Audience").Click+=(s,e)=>Link("https://console.cloud.google.com/auth/audience");
        B("Clients").Click+=(s,e)=>Link("https://console.cloud.google.com/auth/clients");
        Get<StackPanel>("Google").Drop+=(s,e)=>{
            if(busy||provider.SelectedIndex!=1)return;
            var files=e.Data.GetData(DataFormats.FileDrop) as string[];
            if(files!=null&&files.Length==1)LoadClient(files[0]);
        };
        B("Import").Click+=(s,e)=>ImportGoogle();
        Get<ComboBox>("Reuse").SelectionChanged+=(s,e)=>GoogleMode();
        provider.SelectedIndex=0;
        PoolToggle.Click+=async(s,e)=>{
            if(PoolToggle.IsChecked==true)await ChooseMembers();
            else PoolPage(false);
        };
        Get<CheckBox>("AllMembers").Click+=(s,e)=>SelectAllMembers();
        B("PoolBack").Click+=(s,e)=>PoolPage(false);
        B("PoolCreate").Click+=async(s,e)=>await CreatePool();
        B("Setup").Click+=(s,e)=>Wizard(true);
        B("Back").Click+=async(s,e)=>{
            if(!busy){Wizard(false);await Refresh();return;}
            if(login==null)return;
            B("Back").IsEnabled=false;
            T("CloudStatus").Text="Отменяю вход…";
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
                using(var sample=new MemoryStream(Encoding.UTF8.GetBytes("{\"installed\":{\"client_id\":\"demo.apps.googleusercontent.com\",\"client_secret\":\"test-only\"}}")))ReadGoogle(sample);
                PoolPage(true);
                Member("aa","yandex",500,true);Member("bb","dropbox",300,false);Member("cc","drive",null,false);
                var all=Get<CheckBox>("AllMembers");
                all.IsChecked=true;SelectAllMembers();
                bool groupOK=Picked().Length==2&&B("PoolCreate").IsEnabled;
                all.IsChecked=false;SelectAllMembers();
                groupOK=groupOK&&Picked().Length==0&&!B("PoolCreate").IsEnabled;
                PoolPage(false);
                RenameView(true);
                Get<TextBox>("LabelInput").Text="Фото и видео";
                SaveLabel();
                bool renamed=name=="lab"&&remote.Text=="Фото и видео"&&File.ReadAllText(LabelFile("lab"))=="Фото и видео";
                var synthetic=ReadChoices("{\"State\":\"driveid_final\",\"Option\":{\"Name\":\"config_driveid\",\"Examples\":[{\"Value\":\"fake\",\"Help\":\"OneDrive (personal)\"}]}}");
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
                File.WriteAllText(Path.Combine(root,"panel-test.log"),"label="+renamed+" drivesParsed="+(synthetic.Option.Examples.Length==1)+" group="+groupOK+" startup="+startupOK+" restored="+restored+" duplicate="+duplicate+" rclone="+installed+" drives="+drive.Items.Count+" source="+name+" ready="+B("Connect").IsEnabled);
                Reply("smoke");
            }
#endif
        };
#if CHECK_TRAY
        if(args.Length==1&&args[0]=="--smoke"){win.ShowInTaskbar=false;win.Opacity=0;win.ShowActivated=false;}

#endif
        win.Closing+=(s,e)=>{
            if(!busy)return;
            e.Cancel=true;
            if(login!=null){
                closeAfterCancel=true;
                try{login.StandardInput.Close();}catch(IOException){}
            }else T("Detail").Text="Дождись завершения текущей операции.";
        };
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
    readonly Dictionary<string,string> labels=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    readonly List<string> idsByIndex=new List<string>();
    string LabelFile(string id){return Path.Combine(storage,"label-"+id+".txt");}
    string Display(string id){
        string label;
        return labels.TryGetValue(id,out label)?label:id;
    }
    void AddRemote(string id){
        idsByIndex.Add(id);
        remote.Items.Add(Display(id));
    }
    void SelectRemote(string id){
        remote.SelectedIndex=Math.Max(0,idsByIndex.IndexOf(id)+1);
    }
    void RenameView(bool show){
        Get<Border>("RenameView").Visibility=show?Visibility.Visible:Visibility.Collapsed;
        Get<StackPanel>("Dashboard").Visibility=PoolToggle.Visibility=B("Setup").Visibility=show?Visibility.Collapsed:Visibility.Visible;
        if(!show)return;
        T("RenameHint").Text="Новое имя появится в списке и в Проводнике при подключении. Папки и файлы в облаке не изменятся.";
        var box=Get<TextBox>("LabelInput");
        box.Text=Display(current);
        T("RenameStatus").Text="До 32 символов. Исходное имя подключения — "+current+".";
        box.Focus();box.SelectAll();
    }
    void SaveLabel(){
        var id=current;
        string label=Get<TextBox>("LabelInput").Text.Trim();
        if(id==""||id=="-"||!Regex.IsMatch(id,@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{1,47}\z"))return;
        if(label.Length==0||label.Length>32||label.IndexOfAny(Path.GetInvalidFileNameChars())>=0||label.EndsWith(".")||label.StartsWith("-")||label.Any(char.IsControl)){
            T("RenameStatus").Text="Укажи непустое имя без служебных символов Windows.";return;
        }
        if(label=="Локальное демо"||services.Keys.Any(k=>k!=id&&(String.Equals(k,label,StringComparison.OrdinalIgnoreCase)||String.Equals(Display(k),label,StringComparison.OrdinalIgnoreCase)))){
            T("RenameStatus").Text="Это имя уже используется другим диском.";return;
        }
        try{
            Directory.CreateDirectory(storage);
            File.WriteAllText(LabelFile(id),label,new UTF8Encoding(false));
            labels[id]=label;
            int index=remote.SelectedIndex;
            busy=true;
            try{remote.Items[index]=label;remote.SelectedIndex=index;}
            finally{busy=false;Update();}
            RenameView(false);
            Message("Имя сохранено",mounted?"Переподключи диск, чтобы обновить имя в Проводнике.":"В Проводнике диск будет называться «"+label+"».");
        }catch(Exception){T("RenameStatus").Text="Не удалось сохранить имя. Проверь доступ к папке настроек.";}
    }
    void ScopeChanged(object sender,RoutedEventArgs e){
        if(!busy){readOnly.IsChecked=true;Ready();}
        Update();
    }
    void Update(){
        bool edit=!busy&&!mounted;
        bool cloud=mounted?args.Length>3&&args[3]!="-":name.Length!=0;
        T("TitleDrive").Text=drive.SelectedItem==null?"Нет свободной буквы":"Диск "+drive.SelectedItem;
        scope.Visibility=cloud&&!pooled?Visibility.Visible:Visibility.Collapsed;
        T("PoolBadge").Visibility=pooled?Visibility.Visible:Visibility.Collapsed;
        T("ScopeTitle").Text=pooled?"Тип диска":"Что открыть на диске";
        PoolToggle.IsEnabled=edit&&installed;
        B("Forget").Content=pooled?"Удалить группу":"Удалить подключение";
        scope.IsEnabled=edit&&cloud;
        T("ScopeTitle").Visibility=cloud?Visibility.Visible:Visibility.Hidden;
        B("Forget").Visibility=B("Space").Visibility=cloud&&!mounted?Visibility.Visible:Visibility.Collapsed;
        B("Forget").IsEnabled=B("Space").IsEnabled=edit&&installed&&cloud;
        T("Summary").Text=cloud?(useRoot?"В Проводнике видны все файлы аккаунта. Место общее для всех папок.":"Видны только файлы из папки DriveMount. Остальные скрыты, но тоже занимают место."):"Тестовая папка на этом компьютере. Можно работать без облака.";
        if(pooled)T("Summary").Text="Общий диск из "+groups[current].Length+" облаков. Новые файлы идут туда, где больше места.";
        B("Connect").IsEnabled=!busy&&(mounted||(driver&&installed&&drive.SelectedIndex>=0));
        B("Setup").IsEnabled=edit&&installed;
        B("Refresh").IsEnabled=!busy&&(!mounted||args[2]=="ready");
        B("Speed").IsEnabled=B("Check").IsEnabled=edit&&cloud&&installed;
        drive.IsEnabled=remote.IsEnabled=readOnly.IsEnabled=edit;
        foreach(var mode in new[]{"Auto","Game","Fast"})Get<RadioButton>(mode).IsEnabled=edit;
    }
    [DataContract] class GoogleFile {
        [DataMember(Name="installed")] public GoogleClient Client {get;set;}
    }
    [DataContract] class GoogleClient {
        [DataMember(Name="client_id")] public string Id {get;set;}
        [DataMember(Name="client_secret")] public string Secret {get;set;}
    }
    GoogleClient client;
    static GoogleClient ReadGoogle(Stream stream){
        if(stream.Length>65536)throw new FormatException();
        var parsed=(GoogleFile)new DataContractJsonSerializer(typeof(GoogleFile)).ReadObject(stream);
        var c=parsed.Client;
        if(c==null||!Regex.IsMatch(c.Id??"",@"\A[A-Za-z0-9._-]{1,200}\.apps\.googleusercontent\.com\z")||
            !Regex.IsMatch(c.Secret??"",@"\A[A-Za-z0-9._-]{1,256}\z"))throw new FormatException();
        return c;
    }
    void GoogleMode(){
        if(Get<ComboBox>("Provider").SelectedIndex!=1)return;
        var reuse=Get<ComboBox>("Reuse");
        bool personal=client!=null||reuse.SelectedIndex>0;
        B("Login").IsEnabled=!busy;
        B("Login").Content=personal?"Войти через Google  ↗":"Войти через rclone  ↗";
        T("GoogleInfo").Text=personal?"Вход через твой OAuth-клиент. Выбери аккаунт Google в браузере.":"Общий вход rclone отключается поэтапно. Для надёжного входа выбери JSON клиента Google или перетащи его сюда.";
    }
    void ResetGoogle(){
        client=null;
        if(!busy)B("Login").IsEnabled=true;
        Get<StackPanel>("Google").Visibility=Get<ComboBox>("Provider").SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;
        Get<StackPanel>("Steps").Visibility=Visibility.Collapsed;
        B("Login").Content=Get<ComboBox>("Provider").SelectedIndex==1?"Войти через Google  ↗":"Войти через браузер  ↗";
        var reuse=Get<ComboBox>("Reuse");
        reuse.Items.Clear();reuse.Items.Add("Общий клиент rclone");
        if(Get<ComboBox>("Provider").SelectedIndex==1)
            foreach(var pair in services.Where(x=>x.Value=="drive"&&File.Exists(Path.Combine(storage,"google-"+x.Key+".conf"))))
                reuse.Items.Add(pair.Key);
        reuse.Visibility=reuse.Items.Count>1?Visibility.Visible:Visibility.Collapsed;
        reuse.SelectedIndex=reuse.Items.Count>1?1:0;
        GoogleMode();
        B("Import").Content="Выбрать JSON";
        T("CloudStatus").Text="";
    }
    void ImportGoogle(){
        if(client!=null){ResetGoogle();return;}
        var picker=new Microsoft.Win32.OpenFileDialog{Title="OAuth-клиент Google для ПК",Filter="JSON (*.json)|*.json",CheckFileExists=true};
        if(picker.ShowDialog(win)!=true)return;
        LoadClient(picker.FileName);
    }
    void LoadClient(string path){
        try{
            if(!String.Equals(Path.GetExtension(path),".json",StringComparison.OrdinalIgnoreCase)||path.StartsWith(@"\\")||new FileInfo(path).Length>65536)throw new FormatException();
            using(var file=File.OpenRead(path))client=ReadGoogle(file);
            Get<ComboBox>("Reuse").Visibility=Visibility.Collapsed;
            GoogleMode();
            B("Login").IsEnabled=true;
            T("GoogleInfo").Text="Личный клиент Google. ID и секрет сохранятся на этом ПК в папке настроек Drive Mount.";
            B("Import").Content="Сбросить выбор";
            Get<StackPanel>("Steps").Visibility=Visibility.Collapsed;
            T("CloudStatus").Text="";
        }catch{
            ResetGoogle();
            T("CloudStatus").Text="Нужен JSON клиента OAuth типа Desktop app. Создай его в Google Cloud.";
            B("Login").IsEnabled=false;
            B("Import").Content="Выбрать другой JSON";
        }
    }
    [DataContract] class DriveReply {
        [DataMember] public string State {get;set;}
        [DataMember] public string Error {get;set;}
        [DataMember] public DriveQuestion Option {get;set;}
    }
    [DataContract] class DriveQuestion {
        [DataMember] public string Name {get;set;}
        [DataMember] public DriveChoice[] Examples {get;set;}
    }
    [DataContract] class DriveChoice {
        [DataMember] public string Value {get;set;}
        [DataMember] public string Help {get;set;}
    }
    DriveChoice[] choices;
    string pendingAccount;
    static DriveReply ReadChoices(string text){
        try{
            using(var data=new MemoryStream(Encoding.UTF8.GetBytes(text)))
                return (DriveReply)new DataContractJsonSerializer(typeof(DriveReply)).ReadObject(data);
        }catch{throw new IOException("Microsoft не вернул список дисков. Попробуй завершить вход ещё раз.");}
    }
    void ClearChoices(){
        choices=null;pendingAccount=null;
        Get<StackPanel>("Microsoft").Visibility=Visibility.Collapsed;
        Get<ComboBox>("MicrosoftDrive").Items.Clear();
        Get<ComboBox>("Provider").IsEnabled=Get<TextBox>("Account").IsEnabled=true;
    }
    async Task<bool> OneDrive(string id){
        var picker=Get<ComboBox>("MicrosoftDrive");
        if(choices==null){
            string response=await Login((services.ContainsKey(id)&&services[id]=="onedrive"?"select-drive "+id:"add "+id+" onedrive"));
            var reply=ReadChoices(response);
            if(reply==null||!String.IsNullOrEmpty(reply.Error)||reply.Option==null||reply.Option.Name!="config_driveid"||reply.Option.Examples==null)
                throw new IOException("Не удалось получить диски Microsoft. Открой OneDrive в браузере и повтори вход.");
            var list=reply.Option.Examples.Where(c=>c!=null&&Regex.IsMatch(c.Value??"",@"\A[A-Za-z0-9!_.-]{1,256}\z")).ToArray();
            if(list.Length==0)throw new IOException("В этом аккаунте Microsoft нет доступных дисков.");
            choices=list;pendingAccount=id;
            foreach(var item in list)picker.Items.Add(String.IsNullOrWhiteSpace(item.Help)?"Диск "+(picker.Items.Count+1):item.Help);
            picker.SelectedIndex=Math.Max(0,Array.FindIndex(list,x=>String.Equals(x.Help,"OneDrive (personal)",StringComparison.OrdinalIgnoreCase)));
            if(list.Length>1){
                Get<StackPanel>("Microsoft").Visibility=Visibility.Visible;
                B("Login").Content="Подключить выбранный диск";
                T("CloudStatus").Text="Вход выполнен. Выбери нужный диск и подтверди подключение.";
                return false;
            }
        }
        if(id!=pendingAccount||picker.SelectedIndex<0)throw new IOException("Выбери диск Microsoft.");
        var selected=choices[picker.SelectedIndex].Value;
        var result=await Login("select-drive "+id+" "+selected);
        if(String.IsNullOrWhiteSpace(result)){await ReadQuota(id);return true;}
        var done=ReadChoices(result);
        if(done==null||!String.IsNullOrEmpty(done.Error)||!String.IsNullOrEmpty(done.State)||done.Option!=null)
            throw new IOException("Microsoft не подтвердил выбранный диск. Повтори попытку.");
        return true;
    }
    Process login;
    bool closeAfterCancel;
    async Task<string> Login(string command){
        var response=new StringBuilder();
        bool finishing=command.StartsWith("select-drive ");
        var info=new ProcessStartInfo(cli,command){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root,
            RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        info.EnvironmentVariables["DRIVE_MOUNT_BATCH"]="1";
        info.EnvironmentVariables["DRIVE_MOUNT_LOGIN_PIPE"]="1";
        bool custom=client!=null&&Get<ComboBox>("Provider").SelectedIndex==1;
        var reuse=Get<ComboBox>("Reuse");
        if(!custom&&Get<ComboBox>("Provider").SelectedIndex==1&&reuse.SelectedIndex>0)
            info.EnvironmentVariables["DRIVE_MOUNT_REUSE"]=(string)reuse.SelectedItem;
        if(custom)info.EnvironmentVariables["DRIVE_MOUNT_CUSTOM_GOOGLE"]="1";
        using(var p=Process.Start(info)){
            login=p;
            B("Back").Content="Отменить вход";B("Back").IsEnabled=true;
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
            var elapsed=Stopwatch.StartNew();
            Action waiting=()=>{
                if(finishing){
                    T("CloudStatus").Text="Завершаем подключение. Осталось до "+Math.Max(0,45-(int)elapsed.Elapsed.TotalSeconds)+" с.";return;
                }
                int left=Math.Max(0,600-(int)elapsed.Elapsed.TotalSeconds);
                T("CloudStatus").Text="Ожидаем ответ браузера на 127.0.0.1:53682. Осталось "+(left/60)+":"+(left%60).ToString("00")+". Оставь это окно открытым.";
            };
            timer.Tick+=(s,e)=>waiting();
            if(finishing){waiting();timer.Start();}
            try{
                var errors=p.StandardError.ReadToEndAsync();
                if(custom){
                    var data=Encoding.ASCII.GetBytes(client.Id+"\n"+client.Secret+"\n");
                    try{p.StandardInput.BaseStream.Write(data,0,data.Length);p.StandardInput.BaseStream.Flush();}
                    catch(IOException){if(!p.HasExited)throw;}
                    finally{Array.Clear(data,0,data.Length);}
                }
                string line;
                while((line=await p.StandardOutput.ReadLineAsync())!=null){
                    if(line.StartsWith("{")||response.Length>0)response.AppendLine(line);
                    if(line=="AUTH_WAIT"){waiting();timer.Start();}
                    if(line=="AUTH_RECEIVED"){
                        finishing=true;elapsed.Restart();timer.Start();
                        T("CloudStatus").Text="Ответ браузера получен. Завершаем вход в облако…";
                    }
                }
                await Task.Run(()=>p.WaitForExit());
                string message=(await errors).Trim();
                if(p.ExitCode!=0)throw new IOException(message.Length==0?"Не удалось завершить вход. Повтори попытку.":message);
                return response.ToString();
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
                try{await Catalog();}catch{}
                T("State").Text=args[2]=="ready"?"ДИСК ПОДКЛЮЧЁН":"ПОДКЛЮЧЕНИЕ";
                drive.Items.Add(args[0]+":");drive.SelectedIndex=0;
                remote.Items.Add(args.Length>3&&args[3]!="-"?Display(args[3]):"Локальное демо");remote.SelectedIndex=0;
                scope.SelectedIndex=args.Length>5&&args[5]=="root"?1:0;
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
                scope.SelectedIndex=prev.ElementAtOrDefault(4)=="root"?1:0;
                readOnly.IsChecked=prev[3]!="rw";
            }
            drive.Items.Clear();remote.Items.Clear();idsByIndex.Clear();
            uint occupied=GetLogicalDrives();
            for(char c='D';c<='Z';c++)if((occupied&(1u<<(c-'A')))==0)drive.Items.Add(c+":");
            if(drive.Items.Count>0)drive.SelectedIndex=Math.Max(0,drive.Items.IndexOf(letter));
            remote.Items.Add("Локальное демо");remote.SelectedIndex=0;
            Message("Проверяю компоненты…","Список подключений хранится на этом ПК.");
            driver=installed=false;
            var info=await Run("doctor");
            installed=info.Contains("rclone v");
            driver=info.Contains("WinFsp: DLL");
            await Catalog();
            foreach(string item in services.Keys)AddRemote(item);
            SelectRemote(prefer);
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
        ClearChoices();
        ResetGoogle();
        Get<StackPanel>("Dashboard").Visibility=PoolToggle.Visibility=B("Setup").Visibility=show?Visibility.Collapsed:Visibility.Visible;
        Get<StackPanel>("Wizard").Visibility=show?Visibility.Visible:Visibility.Collapsed;
        T("CloudStatus").Text="";
        ((ScrollViewer)win.Content).ScrollToTop();
        if(show){
            int n=1;
            while(services.Keys.Contains("disk"+n,StringComparer.OrdinalIgnoreCase))n++;
            Get<TextBox>("Account").Text="disk"+n;
        }
    }
    async Task Setup(){
        string id=Get<TextBox>("Account").Text.Trim();
        if(!Regex.IsMatch(id,@"^[a-zA-Z0-9][a-zA-Z0-9_-]{1,47}$")){
            T("CloudStatus").Text="Начни имя с латинской буквы или цифры. Например, disk1.";return;
        }
        var provider=Get<ComboBox>("Provider");
        string backend=new[]{"yandex","drive","dropbox","onedrive","box","pcloud"}[provider.SelectedIndex];
        busy=true;
        Get<ComboBox>("Reuse").IsEnabled=B("Import").IsEnabled=B("Back").IsEnabled=B("Login").IsEnabled=provider.IsEnabled=Get<TextBox>("Account").IsEnabled=false;
        T("CloudStatus").Text="Запускаем локальный обработчик входа…";
        try{
            Get<ComboBox>("MicrosoftDrive").IsEnabled=false;
            if(backend=="onedrive"){
                if(!await OneDrive(id))return;
            }else await Login("add "+id+" "+backend);
            await Refresh();
            Wizard(false);
            if(services.ContainsKey(id)){
                SelectRemote(id);
                readOnly.IsChecked=true;
                Message("Облако добавлено","Нажми «Проверить», чтобы открыть или создать папку DriveMount.");
            }
        }catch(Exception e){
            T("CloudStatus").Text=e.Message;

        }
        finally{
            Get<ComboBox>("Reuse").IsEnabled=B("Import").IsEnabled=B("Back").IsEnabled=B("Login").IsEnabled=provider.IsEnabled=Get<TextBox>("Account").IsEnabled=true;
            Get<ComboBox>("MicrosoftDrive").IsEnabled=true;
            if(choices!=null)provider.IsEnabled=Get<TextBox>("Account").IsEnabled=false;
            busy=false;Update();
            if(closeAfterCancel)win.Close();
        }
    }
    [DataContract] class Quota {
        [DataMember(Name="total")] public long? Total {get;set;}
        [DataMember(Name="free")] public long? Free {get;set;}
        [DataMember(Name="used")] public long? Used {get;set;}
    }
    static string Volume(long n){
        return n>=1073741824?(n/1073741824.0).ToString("0.##")+" ГиБ":(n/1048576.0).ToString("0.##")+" МиБ";
    }
    readonly Dictionary<string,string> services=new Dictionary<string,string>();
    readonly Dictionary<string,string[]> groups=new Dictionary<string,string[]>();
    readonly Dictionary<string,long> freeSpace=new Dictionary<string,long>();
    string current {get{return mounted&&args.Length>3?args[3]:name;}}
    bool pooled {get{return groups.ContainsKey(current);}}
    CheckBox PoolToggle {get{return Get<CheckBox>("Pool");}}
    bool batching;
    void SelectAllMembers(){
        bool all=Get<CheckBox>("AllMembers").IsChecked==true;
        batching=true;
        foreach(var box in Get<StackPanel>("Members").Children.OfType<CheckBox>())
            if(box.IsEnabled)box.IsChecked=all;
        batching=false;Totals();
    }
    string[] Picked(){
        return Get<StackPanel>("Members").Children.OfType<CheckBox>().Where(x=>x.IsChecked==true).Select(x=>(string)x.Tag).ToArray();
    }
    void Totals(){
        if(batching)return;
        var ids=Picked();
        Get<CheckBox>("AllMembers").IsEnabled=!busy&&freeSpace.Count>0;
        Get<CheckBox>("AllMembers").IsChecked=freeSpace.Count>0&&ids.Length==freeSpace.Count;
        T("SelectedCount").Text=ids.Length+" из "+freeSpace.Count;
        double total=ids.Sum(x=>(double)freeSpace[x]);
        T("Total").Text=ids.Length==0?"Выбери хранилища":String.Format("Свободно {0:0.##} ГиБ",total/1073741824);
        T("Limit").Text=ids.Length==0?"Не выбирай два подключения одного аккаунта.":"Файл хранится целиком. По свободному месту предел для одного файла — "+Volume(ids.Max(x=>freeSpace[x]))+".";
        B("PoolCreate").IsEnabled=!busy&&ids.Length>=2;
    }
    void PoolPage(bool show){
        PoolToggle.IsChecked=show;
        Get<StackPanel>("PoolView").Visibility=show?Visibility.Visible:Visibility.Collapsed;
        Get<StackPanel>("Dashboard").Visibility=B("Setup").Visibility=show?Visibility.Collapsed:Visibility.Visible;
        ((ScrollViewer)win.Content).ScrollToTop();
    }
    void Member(string id,string type,long? space,bool selected){
        var box=new CheckBox{Tag=id,Margin=new Thickness(1,8,2,8),IsEnabled=space.HasValue};
        string provider=type=="drive"?"Google Диск":type=="yandex"?"Яндекс Диск":type=="onedrive"?"OneDrive":type=="dropbox"?"Dropbox":type=="pcloud"?"pCloud":type=="box"?"Box":type;
        box.Content=Display(id)+"   ·   "+provider+"   ·   "+(space.HasValue?Volume(space.Value)+" свободно":"нет данных о месте");
        if(space.HasValue)freeSpace[id]=space.Value;
        box.Checked+=(s,e)=>Totals();box.Unchecked+=(s,e)=>Totals();
        Get<StackPanel>("Members").Children.Add(box);
        box.IsChecked=selected;
    }
    async Task ChooseMembers(){
        PoolPage(true);
        var list=Get<StackPanel>("Members");
        list.Children.Clear();freeSpace.Clear();
        int n=1;
        while(services.ContainsKey("Pool"+n))n++;
        Get<TextBox>("PoolName").Text="Pool"+n;
        PoolToggle.IsEnabled=B("PoolBack").IsEnabled=false;busy=true;Totals();
        try{
            foreach(var pair in services.Where(x=>x.Value!="union")){
                T("PoolStatus").Text="Проверяю место в "+pair.Key+"…";
                long? bytes=null;
                try{
                    Quota q=await ReadQuota(pair.Key);
                    if(q.Free>=0)bytes=q.Free;
                }catch{}
                Member(pair.Key,pair.Value,bytes,false);
            }
            T("PoolStatus").Text=freeSpace.Count<2?"Нужны два доступных хранилища. Вернись и добавь облако.":"";
        }finally{busy=false;PoolToggle.IsEnabled=B("PoolBack").IsEnabled=true;Totals();}
    }
    async Task CreatePool(){
        string id=Get<TextBox>("PoolName").Text.Trim();
        string[] ids=Picked();
        if(busy||ids.Length<2)return;
        if(!Regex.IsMatch(id,@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{1,47}\z")||services.Keys.Contains(id,StringComparer.OrdinalIgnoreCase)){
            T("PoolStatus").Text="Укажи свободное имя, например Pool1. Допустимы латинские буквы, цифры, дефис и подчёркивание.";return;
        }
        if(!Appearance.Ask("Создать папку DriveMountPools/"+id+" в "+String.Join(", ",ids.Select(Display))+"? Если такие папки уже есть, их содержимое станет видно на общем диске. Убедись, что это разные аккаунты.","Объединить хранилища",true))return;
        busy=true;PoolToggle.IsEnabled=Get<CheckBox>("AllMembers").IsEnabled=B("PoolCreate").IsEnabled=B("PoolBack").IsEnabled=Get<StackPanel>("Members").IsEnabled=Get<TextBox>("PoolName").IsEnabled=false;
        T("PoolStatus").Text="Создаю группу и проверяю хранилища…";
        try{
            await Run("pool "+id+" "+String.Join(" ",ids)+" --confirm");
            await Refresh();
            PoolPage(false);
            if(services.ContainsKey(id)){
                SelectRemote(id);readOnly.IsChecked=true;
                Message("Группа "+id+" готова","Выбери букву диска. Для загрузки файлов отключи «Только чтение».");
            }
        }catch(Exception e){T("PoolStatus").Text=e.Message;}
        finally{
            busy=false;B("PoolBack").IsEnabled=Get<StackPanel>("Members").IsEnabled=Get<TextBox>("PoolName").IsEnabled=true;Totals();Update();
        }
    }
    async Task<Quota> ReadQuota(string id){
        string output=await Run("space "+id);
        int start=output.IndexOf('{');
        if(start<0)throw new IOException("Сервис не сообщил размер хранилища.");
        using(var data=new MemoryStream(Encoding.UTF8.GetBytes(output.Substring(start))))
            return (Quota)new DataContractJsonSerializer(typeof(Quota)).ReadObject(data);
    }
    async Task Catalog(){
        string list=await Run("catalog");
        services.Clear();groups.Clear();labels.Clear();
        foreach(string line in list.Split('\n')){
            var parts=line.Trim().Split(' ');
            if(parts.Length<3||parts[0]!="ITEM")continue;
            services[parts[1]]=parts[2];
            try{
                var path=LabelFile(parts[1]);
                if(File.Exists(path))labels[parts[1]]=File.ReadAllText(path).Trim();
            }catch{}
            if(parts[2]=="union"&&parts.Length==4)groups[parts[1]]=parts[3].Split(',');
        }
    }
    async Task Space(){
        string id=name;
        if(!Regex.IsMatch(id,@"^[a-zA-Z0-9][a-zA-Z0-9_-]{1,47}$")||busy||mounted)return;
        busy=true;Update();
        try{
            Message("Проверяю место в "+id,"Запрашиваю квоту у провайдера…");
            Quota q=await ReadQuota(id);
            long? free=q.Free??(q.Total-q.Used);
            string label=free>=0?"Свободно "+Volume(free.Value):"Нет данных о свободном месте";
            if(q.Total>0&&free>=0)label+=" из "+Volume(q.Total.Value);
            Message(label,pooled?"В группе: "+String.Join(", ",groups[id].Select(Display))+". Файл нельзя разделить между облаками.":"Это квота всего аккаунта "+Display(id)+". Выбор папки не меняет объём.");
        }catch(Exception e){Message("Нет данных о месте",e.Message);}
        finally{busy=false;Update();}
    }
    async Task Forget(){
        string id=name;
        if(!Regex.IsMatch(id,@"^[a-zA-Z0-9][a-zA-Z0-9_-]{1,47}$")||busy||mounted)return;
        if(!Appearance.Ask(pooled?"Удалить группу «"+Display(id)+"» с этого ПК? Облака останутся подключёнными, данные в них сохранятся. Проверь завершение загрузки.":"Удалить подключение «"+Display(id)+"» с этого ПК? Файлы в облаке останутся. Проверь, что все изменения загружены. Локальный кэш сохранится отдельно. Для повторного подключения потребуется вход.","Удалить подключение",true))return;
        busy=true;Update();
        string error=null;
        try{
            await Run("forget "+id+" --confirm");
            scope.SelectedIndex=0;readOnly.IsChecked=true;
        }catch(Exception e){error=e.Message;}
        await Refresh();
        if(error!=null)Message("Проверь список подключений",error);
        else Message("Подключение удалено","Файлы в облаке сохранены. Доступ приложения можно отозвать у провайдера.");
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
        if(useRoot&&access=="rw"&&!Appearance.Ask(pooled?"Удаления будут применяться к файлам в папках группы. Разрешить запись?":"Изменения и удаления будут применяться ко всему облаку. Разрешить запись?","Всё облако",true))return;
        try{Directory.CreateDirectory(storage);File.WriteAllLines(preferences,new[]{name,(string)drive.SelectedItem,profile,access,useRoot?"root":"folder"});}
        catch(Exception e){Message("Не удалось сохранить выбор",e.Message);return;}
        Reply(target+" "+drive.SelectedItem.ToString()[0]+" "+profile+(useRoot?" --root":"")+(access=="ro"?" --read-only":""));
    }
    void Preview(string file){
        remote.Items.Add("Локальное демо");AddRemote("MyCloud");remote.SelectedIndex=1;scope.SelectedIndex=1;
        drive.Items.Add("G:");drive.SelectedIndex=0;
        installed=driver=true;Update();Ready();
        Get<CheckBox>("Startup").IsChecked=false;
        Theme(file.Contains("dark"));
        if(file.Contains("pool")){
            PoolPage(true);Get<TextBox>("PoolName").Text="Pool1";
            Member("Personal","yandex",4294967296L,true);
            Member("Files","dropbox",2147483648L,true);
            Member("Photos","drive",8053063680L,false);Totals();
        }
        if(file.Contains("wizard"))Wizard(true);
        if(file.Contains("google")){Get<ComboBox>("Provider").SelectedIndex=1;Get<StackPanel>("Steps").Visibility=Visibility.Visible;}
        if(file.Contains("rename")){RenameView(true);Get<TextBox>("LabelInput").Text="Фото и видео";}
        if(file.Contains("onedrive")){
            Get<ComboBox>("Provider").SelectedIndex=3;
            Get<StackPanel>("Microsoft").Visibility=Visibility.Visible;
            var od=Get<ComboBox>("MicrosoftDrive");
            od.Items.Add("OneDrive (personal)");od.SelectedIndex=0;
            T("CloudStatus").Text="Вход выполнен. Выбери нужный диск и подтверди подключение.";
            B("Login").Content="Подключить выбранный диск";
        }
        var el=(FrameworkElement)win.Content;
        Size size=new Size(658,file.Contains("google")||file.Contains("onedrive")?810:667);
        el.Measure(size);el.Arrange(new Rect(size));el.UpdateLayout();
        var bitmap=new RenderTargetBitmap(658,file.Contains("google")||file.Contains("onedrive")?810:667,96,96,PixelFormats.Pbgra32);
        bitmap.Render(el);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using(var output=File.Create(file))encoder.Save(output);
    }
}
