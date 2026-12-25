using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private sealed class AnswerStub:IClassificationProvider
        {
            internal int Calls,Delay;internal string Sent;
            internal int Status=200;
            internal string Response=Envelope("从 .drp 后缀看，这可能是 DaVinci Resolve 的工程导出文件。它通常记录时间线和剪辑设置，未必包括原始视频。建议先在原软件中核对工程和素材路径，再确认备份是否可用。");
            public async Task<ApiAnswer> Send(Uri address,string key,AiPacket body,CancellationToken ct)
            {
                Calls++;Sent=body.Body;
                if(Delay>0)await Task.Delay(Delay,ct).ConfigureAwait(false);
                return new ApiAnswer{Body=Response,Status=Status};
            }
        }
        private static void QuestionTests()
        {
            string files=Dir("本地问答样本"),name="绝不能自动上传的文件.drp",path=Path.Combine(files,name);
            File.WriteAllText(path,"private-document-test-2026");
            var fact=Ntfs.Fact(path);
            var db=new Store(Dir("文件提问库"));
            var local=LocalConfig();local.Save(db,"");
            var fake=new AnswerStub();
            var file=new FileBrief(path,false,123456,"私有类名","个人项目",fact.TagKey,"私人项目名",fact.Changed);
            FileQuestion Ask(string text="这个文件有什么用？")=>new FileQuestion(local,file,text,false);
            string Send(FileQuestion q,bool approved=true,int timeout=800)=>q.Send(db,fake,approved,default,timeout).GetAwaiter().GetResult();
            Case("ASK06 • 仅提供用途事实，阻止模型夹带清理、主动卸载或价值判断",()=>{
                foreach(var suggestion in new[]{"可以直接删除缓存","建议卸载长时间不用的软件","清理即可释放空间","没有保留价值","You can delete this folder."})
                    Require(FileQuestion.ContainsRemovalAdvice(suggestion));
                Require(!FileQuestion.ContainsRemovalAdvice("这是项目备份，移动后可能需要重新链接。"));
            });
            Case("ASK01 • 匿名摘要不含个人路径、名称、原文、归属私有文本或上下文历史",()=>
            {
                var q=Ask();
                string payload=q.Packet.Body;
                foreach(var part in new[]{files,name,"private-document-test-2026","私有类名","个人项目","私人项目名",fact.TagKey,Environment.UserName})
                    Require(!payload.Contains(part),"外发了不应出现在匿名摘要中的信息");
                Require(payload.Contains(".drp") && payload.Contains(q.Question));
                Require(new FileQuestion(local,file,q.Question,true).Preview.Contains(name));
                Blocked(()=>Ask(@"把 C:\Users\私人\机密.txt 也发给模型"));
                Blocked(()=>Ask("sk-private-value"));
                Blocked(()=>Ask("somebody@corp.invalid"));
                Blocked(()=>new FileQuestion(local,file,"上次呢",false,@"C:\不应发送"));
                Eq(fake.Calls,0);Eq(db.Spending().Requests,0);
            });
            Case("ASK02 • 确认一次仅发一次，返回值纯文字，不落盘对话",()=>
            {
                var q=Ask();Blocked(()=>Send(q,false));Eq(fake.Calls,0);
                var answer=Send(q);Require(answer.Contains("DaVinci"));Eq(fake.Sent,q.Packet.Body);
                Eq(db.Spending().Tokens,268L);Blocked(()=>Send(q));Eq(fake.Calls,1);
                var follow=new FileQuestion(local,file,"再说说",false,answer);
                Require(follow.Preview.Contains("DaVinci"));Require(!Ask().Preview.Contains("DaVinci"));
                Require(db.Jobs().Count==0&&File.ReadAllText(path)=="private-document-test-2026");
            });
            Case("ASK03 • 服务切换、禁用、限额耗尽、超时与取消不重试",()=>
            {
                var q=Ask();var other=LocalConfig();other.Model="changed";other.Save(db,"");
                Blocked(()=>Send(q));Eq(fake.Calls,1);
                other.Enabled=false;other.Save(db,"");Blocked(()=>Send(new FileQuestion(other,file,"用途",false)));
                other=LocalConfig();other.DailyRequests=1;other.Save(db,"");Blocked(()=>Send(new FileQuestion(other,file,"用途",false)));
                Eq(fake.Calls,1);local.Save(db,"");fake.Delay=400;
                Blocked(()=>Send(Ask(),true,30));Eq(fake.Calls,2);
                using var stop=new CancellationTokenSource();stop.Cancel();
                Blocked(()=>Ask().Send(db,fake,true,stop.Token).GetAwaiter().GetResult());Eq(fake.Calls,2);fake.Delay=0;
            });
            Case("ASK05 • 真实回环 HTTP 核对问答正文、回应和拒绝外部转发",()=>
            {
                var server=new TcpListener(IPAddress.Loopback,0);server.Start();
                int port=((IPEndPoint)server.LocalEndpoint).Port;
                try
                {
                    var cfg=LocalConfig();cfg.Address="http://127.0.0.1:"+port+"/v1/chat/completions";cfg.Save(db,"");
                    foreach(bool redirect in new[]{false,true})
                    {
                        var question=new FileQuestion(cfg,file,"移动会有什么影响？",false);
                        var receive=Task.Run(async()=>
                        {
                            using var client=await server.AcceptTcpClientAsync();
                            client.ReceiveTimeout=5000;client.SendTimeout=5000;
                            using var stream=client.GetStream();
                            var head=new StringBuilder();
                            while(head.Length<12000&&!head.ToString().EndsWith("\r\n\r\n"))
                            {
                                int x=stream.ReadByte();if(x<0)throw new IOException();head.Append((char)x);
                            }
                            Require(head.ToString().StartsWith("POST /v1/chat/completions "));
                            Require(!head.ToString().Contains("Authorization:"));
                            if(head.ToString().ToLowerInvariant().Contains("100-continue"))
                            {
                                var wait=Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");stream.Write(wait,0,wait.Length);
                            }
                            var expected=Encoding.UTF8.GetBytes(question.Packet.Body);
                            var actual=new byte[expected.Length];int i=0;
                            while(i<actual.Length){int n=stream.Read(actual,i,actual.Length-i);if(n==0)throw new IOException();i+=n;}
                            Require(expected.SequenceEqual(actual));
                            var sent=Encoding.UTF8.GetString(actual);
                            Require(!sent.Contains(name) && !sent.Contains("private-document-test-2026") && sent.Contains("移动会有什么影响"));
                            var body=Encoding.UTF8.GetBytes(Envelope("回环演示：先核对工程引用。"));
                            var headers=Encoding.ASCII.GetBytes("HTTP/1.1 "+(redirect?"302 Found\r\nLocation: http://127.0.0.1:"+port+"/elsewhere":"200 OK")+
                                "\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: "+body.Length+"\r\n\r\n");
                            stream.Write(headers,0,headers.Length);stream.Write(body,0,body.Length);
                        });
                        string Call()=>question.Send(db,new ChatCompletions(),true,default,6500).GetAwaiter().GetResult();
                        if(redirect)Blocked(()=>Call());else Require(Call().Contains("回环演示"));
                        Require(receive.Wait(7000));Require(!server.Pending());
                    }
                }
                finally{server.Stop();local.Save(db,"");}
            });
            Case("ASK04 • 非文本工具调用、凭据错误、文件变化一律停止",()=>
            {
                fake.Status=401;Blocked(()=>Send(Ask()));fake.Status=200;
                fake.Response=Info.Json(new{choices=new[]{new{finish_reason="stop",message=new{role="assistant",content="ok",tool_calls=new[]{new{name="move"}}}}}});
                Blocked(()=>Send(Ask()));int count=fake.Calls;
                var q=Ask();File.AppendAllText(path,"updated");Blocked(()=>Send(q));Eq(fake.Calls,count);Eq(db.Jobs().Count,0);
                Require(new FileBrief(Path.Combine(files,".env"),false,1,"","","").AllowName==false);
                Require(new FileBrief(Path.Combine(files,"node_modules"),true,null,"","","").Explanation.Contains("依赖"));
            });
        }
        private static void ExplorerTests()
        {
            var app=IsolatedApp();var db=new Store(Dir("文件整理验证库"));string folder=Dir("剪辑工作室");
            var target=Blob(folder,"海边的一天.drp",54321);
            var sub=Path.Combine(folder,"成片");Directory.CreateDirectory(sub);
            foreach(var n in new[]{"原始素材","工程备份","参考文档","代理媒体"})Directory.CreateDirectory(Path.Combine(folder,n));
            for(int i=0;i<128;i++)Blob(folder,"海岸镜头 "+(i+1).ToString("000")+(i%2==0?".mov":".wav"),i*4096+500);
            var volume=Ntfs.VolumeAt(folder);db.SaveSnapshot(new Snapshot{Volumes={volume}});
            var w=QAWindow(db);
            void DemoShot(string name)
            {
                // 预览素材使用示例地址，实际读写和断言仍针对本次隔离目录。
                var shown=w.Files.Address.Text;
                try{w.Files.Address.Text=@"E:\工作室\海边的一天";w.ToastBox.Visibility=Visibility.Collapsed;Pump(60);Shot(w.Frame,name);}
                finally{w.Files.Address.Text=shown;}
            }
            try
            {
                w.Width=1376;w.Height=830;w.OpenFiles(folder,true,volume.Id);
                var f=w.Files;
                SpinUntil(()=>f.Listing.Items.Count==134 && f.Listing.IsVisible);Pump(220);
                var l=f.Listing;
                void AtTop(){Ui.FindChild<ScrollViewer>(l).ScrollToTop();Pump(130);}
                Point PointOn(int i,double x,double y)
                {
                    var b=(ListBoxItem)l.ItemContainerGenerator.ContainerFromIndex(i);
                    return b.TranslatePoint(new Point(b.ActualWidth*x,b.ActualHeight*y),f.SelectionGrid);
                }
                Case("EX01 • 复选框独立多选，全选、反选、按类型选择与排序保留",()=>
                {
                    var a=Ui.FindChild<CheckBox>((DependencyObject)l.ItemContainerGenerator.ContainerFromIndex(0));
                    var b=Ui.FindChild<CheckBox>((DependencyObject)l.ItemContainerGenerator.ContainerFromIndex(1));
                    a.IsChecked=b.IsChecked=true;Pump();Eq(l.SelectedItems.Count,2);Require(f.HeaderSelection.IsChecked==null);
                    f.SelectScope("invert");Eq(l.SelectedItems.Count,132);
                    f.SelectScope("all");Eq(l.SelectedItems.Count,134);Eq(f.HeaderSelection.IsChecked,true);
                    f.SelectScope("folders");Eq(l.SelectedItems.Count,5);f.Order.SelectedIndex=2;Pump();Eq(l.SelectedItems.Count,5);
                    f.Order.SelectedIndex=0;f.SelectScope("clear");AtTop();
                    l.SelectedItem=l.Items.Cast<FileRow>().First(x=>x.Name.EndsWith(".wav"));
                    f.SelectScope("extension");Eq(l.SelectedItems.Count,64);f.SelectScope("clear");
                });
                Case("EX10 • 真实控件命中区分空白框选、勾选、文件拖动和滚动条",()=>
                {
                    AtTop();f.SelectScope("clear");
                    var row=(ListBoxItem)l.ItemContainerGenerator.ContainerFromIndex(0);
                    bool CanStart(double pos,bool force=false)
                    {
                        var p=new Point(pos,row.ActualHeight*.50);
                        var target=row.InputHitTest(p) as DependencyObject;
                        return FilesView.CanBeginBox(target,false,force,out _,p);
                    }
                    Require(!CanStart(22),"复选框不应转成框选");
                    Require(!CanStart(55),"图标应可拖动");
                    Require(!CanStart(96),"名称应可拖动");
                    Require(CanStart(340),"空白处应可框选");
                    row.IsSelected=true;
                    Require(!CanStart(340),"选中后拖动应保留批量搬移");Require(CanStart(340,true));
                    var bar=Descendants<System.Windows.Controls.Primitives.ScrollBar>(l).First();
                    Require(!FilesView.CanBeginBox(bar,false,true,out _));
                    f.SelectScope("clear");
                    Click(f.BoxToggle);Require(f.Intro.Text.Contains("框选中"));Click(f.BoxToggle);
                });
                Case("EX02 • 矩形正反向框选，Shift 追加，Ctrl 切换，撤回恢复原选择",()=>
                {
                    AtTop();
                    f.BeginPick(PointOn(0,.65,.42),ModifierKeys.None);
                    f.UpdatePick(PointOn(3,.12,.60));Pump();Eq(l.SelectedItems.Count,4);
                    Require(f.SelectionOutline.IsVisible);DemoShot("explorer-box");
                    f.FinishPick(false);Eq(l.SelectedItems.Count,4);
                    f.BeginPick(PointOn(4,.4,.6),ModifierKeys.Shift);f.UpdatePick(PointOn(2,.18,.44));f.FinishPick(false);
                    Eq(l.SelectedItems.Count,5);
                    f.BeginPick(PointOn(1,.2,.7),ModifierKeys.Control);f.UpdatePick(PointOn(3,.7,.33));Eq(l.SelectedItems.Count,2);
                    f.FinishPick(true);Eq(l.SelectedItems.Count,5);
                    f.SelectScope("clear");
                });
                Case("EX03 • 虚拟列表跨屏框选和缩回，卡片选择可带回列表",()=>
                {
                    f.BeginPick(PointOn(0,.05,.25),ModifierKeys.None);var sc=Ui.FindChild<ScrollViewer>(l);
                    for(int j=0;j<6;j++)
                    {
                        f.UpdatePick(new Point(520,sc.ActualHeight-3));sc.ScrollToVerticalOffset(sc.VerticalOffset+165);Pump(45);
                    }
                    f.UpdatePick(new Point(520,sc.ActualHeight-3));Require(l.SelectedItems.Count>18);
                    sc.ScrollToTop();Pump(120);f.UpdatePick(PointOn(1,.6,.65));Eq(l.SelectedItems.Count,2);f.FinishPick(true);
                    f.TileMode.IsChecked=true;Pump(250);AtTop();
                    f.BeginPick(PointOn(0,.1,.2),ModifierKeys.None);f.UpdatePick(PointOn(2,.8,.75));Eq(l.SelectedItems.Count,3);Pump();
                    DemoShot("explorer-cards");f.FinishPick(false);
                    f.ListMode.IsChecked=true;Pump();Eq(l.SelectedItems.Count,3);
                    f.ListMode.IsChecked=true;f.SelectScope("clear");Pump();
                });
                Case("EX04 • 后退与前进保留目录身份、筛选和排序，定位文件不代替勾选",()=>
                {
                    f.Search.Text="海岸";f.Order.SelectedIndex=3;Pump(230);Eq(l.Items.Count,128);
                    f.Go(sub);SpinUntil(()=>f.DirectoryPath==sub);Require(f.BackOne());SpinUntil(()=>f.DirectoryPath==folder);
                    Eq(f.Search.Text,"海岸");Eq(f.Order.SelectedIndex,3);Require(f.ForwardOne());SpinUntil(()=>f.DirectoryPath==sub);
                    w.Navigate(PageId.Home);w.LocateInFolder(target,volume.Id,Ntfs.TryTag(target));SpinUntil(()=>l.Items.Count==134);Pump();
                    var found=l.Items.Cast<FileRow>().Single(x=>x.Highlight);Eq(found.Path,target);Eq(l.SelectedItems.Count,0);
                    w.Width=840;w.Height=545;Pump(200);DemoShot("explorer-narrow");w.Width=1376;w.Height=830;Pump();
                    Eq(db.Jobs().Count,0);
                });
                Case("EX11 • 固定位置与取消固定，卡片切换列表保留全部选择",()=>
                {
                    w.HideDrawer();f.SelectScope("all");
                    f.TileMode.IsChecked=true;Pump();Eq(l.SelectedItems.Count,134);
                    f.ListMode.IsChecked=true;f.SelectScope("clear");Pump();
                    ((MenuItem)f.FavoriteMenu().Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Require(db.Get("places5").Contains("剪辑工作室"));
                    ((MenuItem)f.FavoriteMenu().Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Eq(db.Get("places5"),"[]");
                    w.ToastBox.Visibility=Visibility.Collapsed;
                });
                Case("EX05 • 问 AI 从单文件进入，离线、本机服务、预览、确认、追问和关窗取消",()=>
                {
                    l.SelectedItem=l.Items.Cast<FileRow>().Single(x=>x.Path==target);
                    Button Action(string caption)=>Descendants<Button>(w.PaneFoot).First(b=>AutomationProperties.GetName(b)==caption);
                    Click(f.AskFile);SpinUntil(()=>w.Shade.IsVisible && w.PaneContent.Content is StackPanel);Pump();
                    Require(Action("配置模型").IsVisible);Eq(db.Spending().Requests,0);DemoShot("ask-local");w.HideDrawer();
                    var provider=new AnswerStub();w.QuestionProviderForTest=provider;LocalConfig().Save(db,"");
                    Click(f.AskFile);SpinUntil(()=>w.PaneContent.Content is StackPanel);Pump();Click(Action("预览提问"));Pump();
                    Eq(provider.Calls,0);DemoShot("ask-preview");Click(Action("确认发送"));SpinUntil(()=>w.PaneTitle.Text=="文件问答");
                    Eq(provider.Calls,1);Require(!provider.Sent.Contains(Path.GetFileName(target)));
                    Pump();DemoShot("ask-reply");
                    var input=Descendants<TextBox>(w.PaneContent).First(x=>AutomationProperties.GetName(x)=="你的问题");
                    input.Text="请解释素材引用";provider.Delay=800;Click(Action("预览提问"));Click(Action("确认发送"));SpinUntil(()=>provider.Calls==2);w.HideDrawer();
                    Pump(180);Require(!w.Shade.IsVisible);Eq(db.Jobs().Count,0);
                });
            }
            finally{w.ForceExit();Pump();app.Shutdown();}
        }
    }
}
