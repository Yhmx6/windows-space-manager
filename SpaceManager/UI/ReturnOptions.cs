using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private void ReturnOptions(WorkPlan source)
        {
            if(!Idle())return;
            var panel=new StackPanel();
            Ui.Explanation("选择一项复制回原来的位置。程序将核对磁盘、目录身份和每个文件的内容。原位置若有后来新增的同名文件，会直接停止。","Body","Sub",14).Gap(0,8).AddTo(panel);
            foreach(var item in source.Items.Where(i=>Transfers.CanReturn(source,i)))
            {
                var button=Ui.Btn(item.Name,async ()=>{
                    HideDrawer();
                    var engine=NewEngine();
                    var plan=await Run("核对移动后的副本",(token,progress)=>engine.PrepareReturn(source.Id,item.Source,token,progress));
                    if(plan==null || shuttingDown || closeAfter)return;
                    if(Preview(plan)=="ok")await ExecutePlan(engine,plan);
                });
                var body=new StackPanel();
                LibraryUi.Trimmed(item.Name,14,"Ink",true).AddTo(body);
                LibraryUi.Trimmed("复制到  "+item.Source,12,"Dim").Gap(4).AddTo(body);
                button.Content=body;button.HorizontalContentAlignment=HorizontalAlignment.Stretch;button.ToolTip=item.Target;
                button.Gap(6).AddTo(panel);
            }
            ShowPanel("复制回原位置",panel,Ui.Btn("取消",HideDrawer),580,"sheet:restore");
        }
    }
}

