using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
namespace SpaceManager
{
    public partial class MainWindow
    {
        private CancellationTokenSource asking;
        internal IClassificationProvider QuestionProviderForTest;
        private void CancelQuestion(){var source=asking;asking=null;source?.Cancel();}
        internal async void AskAbout(string path,bool directory,long? size,string category,string role,string key)
        {
            if(string.IsNullOrEmpty(path)||shuttingDown)return;
            var wait=Ui.Explanation("正在核对文件属性和本机归属…");
            ShowPanel("文件问答",wait,null,560,"ask");
            var data=Data;
            try
            {
                var brief=await Task.Run(()=>
                {
                    long changed=0;
                    string owner="";
                    if(!string.IsNullOrEmpty(key) && Ntfs.SafeParents(path,out _))
                    {
                        var fact=Ntfs.Fact(path);
                        if(fact.TagKey!=key||fact.Folder!=directory)throw new IOException("原位置的对象已变化，请刷新。");
                        changed=fact.Changed;
                        var disk=data.Drive(Ntfs.VolumeAt(path).Id);
                        if(disk?.Generation>0 && disk.Supported)
                        {
                            try
                            {
                                var detail=Index.Detail(disk,key,path);
                                owner=detail.Title;
                                if(!string.IsNullOrEmpty(detail.Role))role=detail.Role;
                                if(!string.IsNullOrEmpty(detail.Category))category=detail.Category;
                                size??=detail.Bytes;
                            }
                            catch(Exception ex) when(Discovery.Recoverable(ex)||ex is Microsoft.Data.Sqlite.SqliteException){}
                        }
                    }
                    return new FileBrief(path,directory,size,category,role,key,owner,changed);
                });
                if(shuttingDown||PaneContent.Content!=wait)return;
                QuestionView(brief,"它通常有什么用？移动它可能影响什么？");
            }
            catch(Exception ex)
            {
                if(!shuttingDown && PaneContent.Content==wait)
                    wait.Text="无法核对这个对象。没有读取正文或发送信息。"+Info.ShortError(ex);
            }
        }
        private void QuestionView(FileBrief file,string draft,string previous="",string error="",bool attachName=false,bool attachPrevious=false)
        {
            var config=AiSettings.Load(Db);
            var body=new StackPanel();
            Ui.Pair(Ui.Text(file.Folder?"文件夹":"文件","Hint"),Ui.Badge("本机判断")).AddTo(body);
            Ui.Explanation(file.Name,"SectionTitle","Ink",19).Gap(4,5).AddTo(body);
            string local=string.Join("  ·  ",new[]{Kind.Display(file.Category),file.Owner,file.Role}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct());
            if(local!="")Ui.Explanation(local,"Hint","Sub",13).Gap(0,6).AddTo(body);
            Ui.Card(Ui.Explanation(file.Explanation,"Body","Ink",14),13).Gap(4).AddTo(body);
            if(previous!="")
            {
                Ui.Section("上一轮回答").AddTo(body);
                Ui.Explanation("模型可能判断错误。请核对文件来源和工程依赖，回答不会触发文件操作。","Hint").Gap(0,6).AddTo(body);
                var answer=Ui.PathText(previous);answer.MaxHeight=195;answer.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
                AutomationProperties.SetName(answer,"上一轮回答");answer.AddTo(body);
            }
            Ui.Section(previous==""?"想了解什么？":"继续提问").AddTo(body);
            var asks=new WrapPanel().AddTo(body);
            var input=Ui.Edit(draft,"你的问题");input.MinHeight=72;input.MaxHeight=158;
            input.TextWrapping=TextWrapping.Wrap;input.AcceptsReturn=true;input.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;input.MaxLength=600;
            foreach(var pair in new[]{("用途","它通常有什么用？哪些信息还不足以确认？"),("能移动吗","移动到其他磁盘可能有什么影响？要先核实哪些依赖？"),("如何核实","怎么确认它属于哪个应用或工程？请给出只读的检查方法。")})
                Ui.Btn(pair.Item1,()=>{input.Text=pair.Item2;input.CaretIndex=input.Text.Length;input.Focus();},"Quiet").Gap(0,5,0,6).AddTo(asks);
            input.AddTo(body);
            var name=new CheckBox{Content="附带名称（不含所在路径）",IsChecked=attachName&&file.AllowName,IsEnabled=file.AllowName}.Gap(10,1).AddTo(body);
            if(!file.AllowName)Ui.Explanation("该位置可能含敏感信息，仅允许匿名摘要。","Hint").AddTo(body);
            var last=new CheckBox{Content="同时发送上一轮提问与回答",IsChecked=attachPrevious,Visibility=Ui.Show(previous!="")}.Gap(4,3).AddTo(body);
            Ui.Explanation("默认只发送匿名摘要和你输入的问题。请勿填写隐私、密钥或完整路径。不会读取文件正文，对话不保存在本机历史中。","Hint").Gap(7).AddTo(body);
            bool ready=config.Enabled && (config.Local || config.HasKey(Db));
            var status=Ui.Explanation(error,"Body","Red",13).Gap(7).AddTo(body);
            bool available=file.Changed!=0;
            if(!available)status.Text="链接、占位文件或身份无法核对的对象仅提供本机说明。";
            var actions=Ui.Row();
            void Settings()=>ConfigureAiFor(()=>QuestionView(file,input.Text,previous));
            if(!ready)
            {
                Ui.Explanation("尚未启用模型。可选择 DeepSeek、本机模型或兼容服务，使用外部服务可能产生费用。","Hint").Gap(5).AddTo(body);
                Ui.Btn("配置模型",Settings,"Primary").AddTo(actions).IsEnabled=available;
            }
            else
            {
                Ui.Btn("模型设置",Settings,"Quiet").AddTo(actions);
                void Preview()
                {
                    try
                    {
                        config.Validate(config.HasKey(Db));
                        var q=new FileQuestion(config,file,input.Text,name.IsChecked==true,last.IsChecked==true?previous:"");
                        PreviewQuestion(config,q,()=>QuestionView(file,input.Text,previous,"",name.IsChecked==true,last.IsChecked==true));
                    }
                    catch(Exception ex){status.Text=Info.ShortError(ex);PaneScroll.ScrollToBottom();}
                }
                Ui.Btn("预览提问",Preview,"Primary").Gap(0,0,8).AddTo(actions).IsEnabled=available;
                input.PreviewKeyDown+=(s,e)=>{if(available&&Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.Enter){e.Handled=true;Preview();}};
            }
            var footer=Ui.Pair(Ui.Text(ready?config.ServiceName+"  ·  "+config.Model:"仅本机说明","Hint"),actions);
            ShowPanel("文件问答",body,footer,565,"ask");
        }
        private void PreviewQuestion(AiSettings profile,FileQuestion question,Action goBack)
        {
            var panel=new StackPanel();
            Ui.Explanation(question.Service,"SectionTitle","Ink",17).AddTo(panel);
            Ui.Explanation(profile.Address,"Hint").Gap(5,10).AddTo(panel);
            Ui.Section("将发送的摘要与问题").AddTo(panel);
            var text=Ui.PathText(question.Preview);AutomationProperties.SetName(text,"发送内容");
            Ui.Card(text,12).AddTo(panel);
            var details=new Expander{Header="查看完整请求正文",Content=Ui.PathText(question.Packet.Body)}.Gap(10).AddTo(panel);
            decimal cost=(question.Packet.InputUpper*profile.InputPerMillion+question.Packet.OutputUpper*profile.OutputPerMillion)/1000000m;
            Ui.Explanation("一次请求，输出上限 "+question.Packet.OutputUpper+" 个令牌。"+
                (profile.Priced?"按当前配置预扣约 "+Units(cost)+" 计费单位，以服务商实际账单为准。":"没有配置单价，无法估算费用。")+
                "服务商可能保留请求日志。","Hint").Gap(12).AddTo(panel);
            var status=Ui.Explanation("","Body","Red",13).Gap(9).AddTo(panel);
            var send=Ui.Btn("确认发送",null,"Primary");var back=Ui.Btn("返回编辑",goBack);
            send.Click+=async(s,e)=>
            {
                if(asking!=null || !send.IsEnabled || !ReferenceEquals(PaneContent.Content,panel))return;
                if(IsTest && QuestionProviderForTest==null){status.Text="测试窗口没有配置隔离服务。";return;}
                using var cancel=asking=new CancellationTokenSource();
                var token=cancel.Token;
                send.IsEnabled=back.IsEnabled=false;send.Content="正在回答…";
                var stop=Ui.Btn("取消请求",()=>{CancelQuestion();goBack();},"Link").Gap(12).AddTo(panel);
                PaneScroll.ScrollToBottom();
                try
                {
                    var provider=IsTest?QuestionProviderForTest:new ChatCompletions();
                    string result=await Task.Run(()=>question.Send(Db,provider,true,token),token);
                    if(shuttingDown || asking!=cancel || token.IsCancellationRequested)return;
                    asking=null;
                    QuestionView(question.File,"","问："+question.Question+"\n答："+result);
                }
                catch(Exception ex)
                {
                    if(shuttingDown || asking!=cancel || token.IsCancellationRequested)return;
                    status.Text=Info.ShortError(ex)+" 返回编辑后可重新预览。";
                    send.Content="未完成";back.IsEnabled=true;stop.Visibility=Visibility.Collapsed;PaneScroll.ScrollToBottom();
                }
                finally{if(asking==cancel)asking=null;}
            };
            ShowPanel("发送前确认",panel,Ui.Pair(back,send),565,"ask-preview");
        }
    }
}
