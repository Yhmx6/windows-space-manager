using System;
using System.Windows;
using System.Windows.Media;

namespace SpaceManager
{
    internal static class Appearance
    {
        private static readonly string[] roles="Fill_F4F7F7 Text_283D55 Fill_AAFFFFFF Fill_D6FFFFFF Text_2059AB Text_206CE0 Edge_428BD4 Text_3C5875 Fill_83CCDEFF Edge_C3D2E1 Fill_96FFFFFF Edge_E0FFFFFF Text_1E344D Fill_22506C9B Text_566C84 Text_AD6413 Text_4A73C6 Text_336D7F Fill_88A4A9 Text_486177 Text_83999E Fill_FFFFFF Edge_DBE7E5 Edge_CEDDDD Fill_D5FFFFFF Edge_EEFFFFFF Edge_D6E0E2 Fill_EDF5FF Edge_BCD4EF Edge_078877 Fill_D7EEE7 Fill_2E609F Edge_2E609F Edge_EBB855 Fill_173D69 Edge_EAC9C3 Fill_FFFBFA Text_4F6669 Fill_E3EBEB Edge_D7E1E0 Edge_028471 Fill_E7EDEE Fill_EAF1F3 Edge_8BB3AE Edge_C8D8D5 Fill_F4F8F7 Fill_E0F1EB Edge_83C8BA Fill_DAE9E4 Fill_B9CBCA Fill_86ABA6 Fill_5B8B83 Fill_EAF4F0 Edge_D2E6DC Text_13584F Edge_EDF2F2 Edge_DAE6E4 Fill_FBFCFB Fill_E5A349 Fill_FFF5DD Fill_F4C56D Fill_F1F7F5 Edge_92C1B7 Fill_E3F4ED Edge_319981 Edge_338A7C Edge_EEF2F3 Text_AA711F Text_80AC9F Edge_EACBC3 Fill_FFF7F4 Text_BA7924 Fill_E6F2ED Text_8A9DA1 Edge_E2EBEA Text_79A89D Edge_E1BFB2 Fill_FFF4EF Text_8B4931 Fill_9CB1B1 Fill_F2F7F5 Fill_E7F4EE Edge_D5EAE1 Text_2E6F60 Text_0F6356 Edge_EDF1F1 Fill_EBF2F1".Split(' ');
        internal static SolidColorBrush Raw(string color)
        {
            var b=(SolidColorBrush)new BrushConverter().ConvertFromString(color);
            b.Freeze();
            return b;
        }
        internal static SolidColorBrush Resolve(string color,string role="")
        {
            var b=Raw(color);
            if (!Desk.Dark) return b;
            var c=b.Color;
            double level=(.213*c.R+.715*c.G+.072*c.B)/255;
            if (role=="Edge") return Raw(level>.73?"#42444B":"#6787A9");
            if (role=="Text")
            {
                if(level>.73)return b;
                return Soft(c,.65,Colors.White);
            }
            if(level>.75)
            {
                if(level>=.987)return Raw(c.A>235?"#18181B":"#1B1C20");
                if(level>.91)return Raw(c.B>c.R+5?"#1A2E43":c.R>c.B+6?"#392A2B":"#222328");
                return Raw("#33363D");
            }
            if (role=="Fill") return b;
            return level<.62?Soft(c,.60,Colors.White):b;
        }
        private static SolidColorBrush Soft(Color original,double amt,Color other)
        {
            var result=new SolidColorBrush(Glass.Blend(original,other,amt,255));
            result.Freeze();
            return result;
        }
        public static void Apply(bool dark)
        {
            Desk.Dark=dark;
            var resources=Application.Current.Resources;
            void Put(string key,string light,string night)=>resources[key]=Raw(dark?night:light);
            Put("Base","#FFFFFF","#000000");
            Put("Paper","#FFFFFF","#191A1D");
            Put("Ink","#182331","#F2F3F5");
            Put("Sub","#485363","#CBD0D8");
            Put("Dim","#505D6C","#BEC5D0");
            Put("Edge","#DFE3E9","#37383E");
            Put("Pale","#F3F4F6","#222226");
            Put("Green","#28518E","#99B9FF");
            Put("Accent","#375D9C","#91B4F3");
            Put("Mint","#E2EBFF","#203553");
            Put("Red","#9F332D","#FFACA7");
            foreach(string token in roles)
            {
                int sep=token.IndexOf('_');
                resources[token]=Resolve("#"+token.Substring(sep+1),token.Substring(0,sep));
            }
        }
    }
}

