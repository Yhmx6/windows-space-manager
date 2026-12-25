using System;
using System.Linq;
using System.Reflection;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void PlanStabilityChecks()
        {
            Case("A11k • 预检与记录格式独立，成员取值顺序不影响复查，逐字段变化均使清单失效",()=>{
                var part=new ManifestFile{Relative="资料.txt",Size=9812,Key="sample"};
                var item=new PlanItem{Source=@"Q:\QA\文件",Target=@"R:\样本",Files={part}};
                var ticket=new PlatformTicket{Identifier="QA"};
                var drive=new VolumeReading{Id="A"};
                var forecast=new SpaceForecast{Id="A"};
                var job=new WorkPlan{Type=WorkType.Copy,Items={item,new PlanItem{Source=@"Q:\QA\另一份"}},
                    Platform=ticket,Readings={drive},Forecast={forecast}};
                string key=job.FreezeKey();int checkedFields=0;
                foreach(object value in new object[]{job,item,part,ticket,drive,forecast})
                foreach(var field in value.GetType().GetProperties(BindingFlags.Public|BindingFlags.Instance)
                    .Where(x=>x.CanWrite && x.CanRead).OrderByDescending(x=>x.Name,StringComparer.Ordinal))
                {
                    var type=Nullable.GetUnderlyingType(field.PropertyType)??field.PropertyType;
                    object initial=field.GetValue(value);
                    object changed;
                    if(type==typeof(string))changed=(string)initial+"核对";
                    else if(type==typeof(long))changed=(initial==null?0L:(long)initial)+1;
                    else if(type==typeof(int))changed=1+(int)initial;
                    else if(type==typeof(uint))changed=1U+(uint)initial;
                    else if(type==typeof(bool))changed=!(bool)initial;
                    else if(type.IsEnum)changed=Enum.GetValues(type).Cast<object>().First(x=>!x.Equals(initial));
                    else if(type.IsClass)changed=null;
                    else throw new InvalidOperationException("新增字段尚未验证 "+field.Name);
                    field.SetValue(value,changed);
                    bool same=job.FreezeKey()==key;
                    Eq(same,value==item && field.Name=="Review",value.GetType().Name+"."+field.Name);
                    field.SetValue(value,initial);Eq(job.FreezeKey(),key);
                    checkedFields++;
                }
                job.Items.Reverse();Require(job.FreezeKey()!=key);job.Items.Reverse();
                Eq(job.FreezeKey(),key);Eq(Info.Read<WorkPlan>(Info.Json(job)).FreezeKey(),key);
                Require(checkedFields>=80);Console.WriteLine("PLAN_VERIFIED fields="+checkedFields+" order=preserved");
            });
        }
    }
}
