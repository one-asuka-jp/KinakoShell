using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
namespace KinakoShell;

public partial class MainWindow : Window
{
    private ConPtySession? session;
    private short cols=100, rows=30;
    private bool ready;
    public MainWindow(){
        InitializeComponent();
        InitializeShells();
        Loaded+=Initialize;
    }
    private async void Initialize(object sender,RoutedEventArgs args){
        try{
            var profile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"KinakoShell","WebView2");
            var env=await CoreWebView2Environment.CreateAsync(null,profile);
            await View.EnsureCoreWebView2Async(env);
            var web=View.CoreWebView2;
            web.Settings.AreDevToolsEnabled=false;
            web.Settings.AreDefaultContextMenusEnabled=false;
            web.Settings.AreBrowserAcceleratorKeysEnabled=false;
            web.Settings.IsStatusBarEnabled=false;
            web.Settings.IsZoomControlEnabled=false;
            web.Settings.AreDefaultScriptDialogsEnabled=false;
            web.SetVirtualHostNameToFolderMapping("terminal.invalid",Path.Combine(AppContext.BaseDirectory,"web"),CoreWebView2HostResourceAccessKind.Deny);
            const string page="https://terminal.invalid/index.html";
            web.NavigationStarting+=(_,e)=>e.Cancel=e.Uri!=page;
            web.NewWindowRequested+=(_,e)=>e.Handled=true;
            web.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            web.WebMessageReceived+=(_,e)=>{
                if(e.Source!=page)return;
                try{Receive(e.WebMessageAsJson);}catch(Exception ex){Status.Text=ex.Message;}
            };
            web.Navigate(page);
        }catch(Exception ex){Status.Text="WebView2 の起動失敗";MessageBox.Show(ex.Message);}
    }
    private void Post(string type,string data="")=>View.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new{type,data}));
    private void Receive(string json){
        using var doc=JsonDocument.Parse(json);
        var msg=doc.RootElement;
        string Data()=>msg.GetProperty("data").GetString()??"";
        switch(msg.GetProperty("type").GetString()){
            case "liveState":
            case "liveFrame":
                if (!collecting || panels == null || msg.GetProperty("id").GetString() != liveGeneration) break;
                if (msg.GetProperty("type").GetString() == "liveState") panels.SetProtection(Data());
                else
                {
                    recent.Clear().Append(Data());
                    clipped = msg.GetProperty("clipped").GetBoolean();
                }
                break;
            case "size":
                cols=(short)Math.Clamp(msg.GetProperty("cols").GetInt32(),2,800);
                rows=(short)Math.Clamp(msg.GetProperty("rows").GetInt32(),2,400);
                session?.Resize(cols,rows);
                if (!ready)
                {
                    ready = true;
                    // Leave the WebView2 event before showing any modal launch confirmation.
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (!IsLoaded || closingAfterStop || session != null) return;
                        if (PrepareShell() is { } profile) Launch(profile);
                        else End("起動を中止しました。シェルを選択してください。");
                    });
                }
                break;
            case "input":
                if(session?.Send(Data())==false)Status.Text="入力が混み合っています。送信内容を確認してください。";
                break;
            case "copy":
                if(Data().Length>0)Clipboard.SetText(Data());
                break;
            case "paste":
                var current=session;
                if(current==null)return;
                var text=Clipboard.GetText();
                if(text.Length>65536){Status.Text="貼り付けは 65,536 文字までです。";return;}
                if(text.Any(char.IsControl)&&MessageBox.Show(this,"改行や制御文字を含みます。コマンドが実行される可能性があります。貼り付けますか？","KinakoShell",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                if(session==current)Post("paste",text);
                break;
        }
    }
    internal void InsertIntoShell(Window owner, string text, bool secret)
    {
        var target = session;
        if (target == null)
        {
            MessageBox.Show(owner, "先に端末を起動してください。");
            return;
        }
        if (text.Length == 0 || text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029' ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
        {
            MessageBox.Show(owner, "改行・制御文字・書式制御文字を含まない1行を選んでください。");
            return;
        }
        var prompt = secret
            ? "選択した登録値を現在の端末に入力しますか？端末の表示や履歴に残る場合があります。"
            : "次の文字列を現在の端末に入力しますか？内容と入力先を確認してください。\n\n" + text;
        if (MessageBox.Show(owner, prompt, "シェルへ挿入（Enter なし）", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (session == target && collecting) Post("liveInsert");
        if (session != target || !target.Send(text))
        {
            MessageBox.Show(owner, "端末が切り替わったか、入力が混み合っています。挿入できませんでした。");
            return;
        }
        Activate();
        View.Focus();
    }

    private async void LocalClick(object sender,RoutedEventArgs args) => await SwitchTo();

    private void Launch(ShellProfile profile){
        var s=new ConPtySession();
        session=s;
        try{
            s.OutputReceived+=data=>Dispatcher.InvokeAsync(()=>{if(session==s){Capture(data);Post("out",data);}});
            s.Finished+=message=>Dispatcher.InvokeAsync(()=>{if(session==s)End(message);});
            s.StartLocal(profile, cols, rows);
            activeShell = profile.DisplayName;
            RunningShell.Text = "実行中  " + activeShell;
            RunningShell.ToolTip = activeShell;
            Post("reset");
            Stop.IsEnabled=true;Local.IsEnabled=ShellChoice.SelectedItem!=null;Local.Content="切り替え";
            Status.Text=activeShell+" 実行中";
            View.Focus();
        }catch(Exception ex){End(ex.Message);}
    }
    private void End(string reason){
        StopLive();
        var old=session;
        session=null;
        if(old!=null)_=Task.Run(old.Dispose);
        activeShell = RunningShell.Text = "";
        RunningShell.ToolTip = null;
        Local.Content = "ローカル起動";
        Stop.IsEnabled=false;Local.IsEnabled=ready && ShellChoice.SelectedItem!=null;
        Status.Text=reason;
    }
    private void EndShell(object sender,RoutedEventArgs args){
        if(Confirm())End("端末を終了しました");
    }
    private bool Confirm()=>session==null||MessageBox.Show(this,$"{activeShell} と実行中の子プロセスを終了しますか？" + (live == null ? "" : "\nライブ共有とログ記録も終了します。"),"KinakoShell",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    private bool closingAfterStop;
    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e){
        if (closingAfterStop && liveFinished != null) { e.Cancel = true; return; }
        if (!closingAfterStop && !Confirm()) { e.Cancel = true; return; }
        if (liveFinished is { } pending)
        {
            e.Cancel = true;
            closingAfterStop = true;
            IsEnabled = false;
            StopLive();
            await Task.Yield();
            await pending.Task;
            Close();
            return;
        }
        var old=session;
        session=null;
        old?.Dispose();
        View.Dispose();
        base.OnClosing(e);
    }
}
