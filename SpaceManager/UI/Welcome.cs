using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        internal bool OfferWelcome()
        {
            if(Db.Flag("startedLocal5") || Db.Flag("offeredIndex3") || Data.Volumes.Any(v=>v.Generation>0))return false;
            WelcomeDisk.Items.Clear();
            foreach(var v in Data.Volumes.Where(v=>v.Supported))
                WelcomeDisk.Items.Add(new System.Windows.Controls.ComboBoxItem{Content=v.Name+"  "+Desk.Label(v)+"   ·   可用 "+Desk.Amount(v.Available),Tag=v.Id});
            if(WelcomeDisk.Items.Count>1)
                WelcomeDisk.Items.Add(new System.Windows.Controls.ComboBoxItem{Content="全部在线 NTFS 磁盘",Tag="*"});
            int index=WelcomeDisk.Items.OfType<System.Windows.Controls.ComboBoxItem>().ToList()
                .FindIndex(x=>HostDisk(x)?.Name=="C:");
            WelcomeDisk.SelectedIndex=WelcomeDisk.Items.Count==0?-1:Math.Max(0,index);
            WelcomeDiskChanged(null,null);
            Rail.IsEnabled=ContentArea.IsEnabled=false;
            WelcomeLayer.Visibility=Visibility.Visible;
            WelcomeDisk.Focus();
            return true;
        }
        private Volume HostDisk(System.Windows.Controls.ComboBoxItem item)=>Data.Drive(item?.Tag as string??"");
        private void WelcomeDiskChanged(object sender,System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if(WelcomeSave==null)return;
            var choice=WelcomeDisk.SelectedItem as System.Windows.Controls.ComboBoxItem;
            var disk=HostDisk(choice);
            bool all=choice?.Tag as string=="*";
            WelcomeSave.Content=all?"扫描全部磁盘":disk!=null?"开始扫描 "+disk.Name:"开始扫描";
            WelcomeSave.IsEnabled=all || disk?.Supported==true;
            WelcomeError.Visibility=Ui.Show(!WelcomeSave.IsEnabled);
            WelcomeError.Text="暂未找到可扫描的 NTFS 磁盘。可以先浏览，接入磁盘后按 F5。";
        }
        private void OpenDeepSeekKeys()
        {
            if(IsTest)return;
            Try(()=>
            {
                using var page=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://platform.deepseek.com/api_keys"){UseShellExecute=true});
            });
        }
        private void SkipWelcome(object sender,RoutedEventArgs e)=>FinishWelcome(false);
        private void SaveWelcome(object sender,RoutedEventArgs e)=>FinishWelcome(true);
        private async void FinishWelcome(bool scan)
        {
            if(!WelcomeLayer.IsVisible||shuttingDown)return;
            var choice=WelcomeDisk.SelectedItem as System.Windows.Controls.ComboBoxItem;
            var disk=HostDisk(choice);
            bool all=choice?.Tag as string=="*";
            if(scan && !all && disk?.Supported!=true){WelcomeDiskChanged(null,null);return;}
            try { Db.Toggle("startedLocal5",true);Db.Toggle("offeredIndex3",true); }
            catch {WelcomeError.Text="无法保存启动偏好，请检查本机数据目录。";WelcomeError.Visibility=Visibility.Visible;if(scan)return;}
            WelcomeLayer.Visibility=Visibility.Collapsed;
            Rail.IsEnabled=ContentArea.IsEnabled=true;
            Home.Surface.Focus();
            if(!scan)return;
            if(all){Home.Surface.SelectDrive(VolumeScreen.EveryDisk);await RefreshAll();}
            else{Home.Surface.SelectDrive(disk.Id);await RefreshDisk(disk);}
        }
        internal async Task ContinueStartup()
        {
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            if(shuttingDown)return;
            if(!Data.Volumes.Any(v=>v.Generation>0) && !Db.Flag("offeredIndex3"))
            {
                if(Current==PageId.Home && !Shade.IsVisible)
                {
                    Home.Surface.OfferScan();
                    Db.Toggle("offeredIndex3",true);
                }
                return;
            }
            if(!IsTest && Db.Flag("scanStartup"))await Scan(false);
            else await ReclassifyIndexed(true);
            if(!shuttingDown && !IsTest)await ResumeIndexed();
        }
    }
}
