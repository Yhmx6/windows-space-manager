using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;

namespace SpaceManager
{
    // Allocate areas before cutting the rectangle. Larger items take whole
    // columns at the left. Later strips split top-to-bottom and, when dense,
    // into small neighbouring cells. Every cut partitions all remaining space.
    internal static class OrderedLayout
    {
        public static int Capacity(double width,double height) =>
            Math.Max(9,Math.Min(30,(int)Math.Floor(Math.Sqrt(Math.Max(0,width*height))/35)));

        internal static double[] Weights(IList<SpaceNode> items,bool overview)
        {
            int n=items.Count;
            if(n==0)return Array.Empty<double>();
            if(n==1)return new[]{1d};
            double greatest=Math.Max(1,items.Max(i=>(double)(i.Bytes??0)));
            double min=overview?.042:Math.Min(.011,.44/n);
            double max=n==2?.82:n<=4?.66:n<=9?.48:.32;
            var weights=items.Select(i=>Math.Pow(Math.Max(.0000000001,(i.Bytes??0)/greatest),overview?.91:.92)).ToArray();
            if(items[n-1].Key=="tail")
                weights[n-1]=Math.Min(weights[n-1],weights.Take(n-1).Sum()*.047);
            double lo=0,hi=1;
            double Area(double k)=>weights.Sum(t=>Math.Max(min,Math.Min(max,t*k)));
            while(Area(hi)<1 && hi<1e14)hi*=2;
            for(int i=0;i<50;i++)
            {
                double mid=(lo+hi)*.5;
                if(Area(mid)<1)lo=mid;
                else hi=mid;
            }
            var amounts=weights.Select(t=>Math.Max(min,Math.Min(max,t*hi))).ToArray();
            double total=amounts.Sum();
            return amounts.Select(x=>x/total).ToArray();
        }

        public static TileSpot[] Arrange(IList<SpaceNode> items, double w,double h, bool overview,double gap,bool dense=false,bool automatic=false)
        {
            if(w<1||h<1||items.Count==0)return Array.Empty<TileSpot>();
            var shares=Weights(items,overview);
            bool content=!overview && items.Any(x=>x.Leaf?.Source is StoragePart part &&
                (part.Entry!=null || part.Poster!=null));
            double characteristic=Math.Sqrt(w*h/items.Count);
            double minWidth=overview?52:Math.Min(86,characteristic*.81);
            double minHeight=overview?46:Math.Min(72,characteristic*.66);
            if(automatic && !overview)
            {
                minWidth=Math.Min(content?131:111,characteristic*.87);
                minHeight=Math.Min(content?94:84,characteristic*.7);
            }
            if(dense && !overview && items.Count>9 && w>=300 && h>=175)
                return DenseCut(shares,w,h,gap,content,minWidth,minHeight);
            TileSpot[] best=null;
            double largestMinimum=-1;
            // Preserve the order, total area and exact data labels. If a
            // narrow slice is hard to hit, blend all areas towards an even
            // distribution and rerun the cuts, changing nothing in the data.
            foreach(double fraction in new[]{0d,.09,.18,.31,.5,.72,.9,1})
            {
                var values=shares.Select(t=>t*(1-fraction)+fraction/items.Count).ToArray();
                var candidate=Partition(values,w,h,overview,gap,content);
                double side=candidate.Min(tile=>Math.Min(tile.Square.Width/minWidth,tile.Square.Height/minHeight));
                if(side>=1)return candidate;
                if(side>largestMinimum){best=candidate;largestMinimum=side;}
            }
            return best;
        }
        // 密集布局按占用连续切分。只在某一侧放不下剩余的可点击方块时调整这一次切线，
        // 让少量极小项目不至于把整页挤成几乎一样大的格子。
        private static TileSpot[] DenseCut(double[] weights,double w,double h,double gap,bool content,double minW,double minH)
        {
            int n=weights.Length;
            var result=new TileSpot[n];
            var prefix=new double[n+1];
            for(int i=0;i<n;i++)prefix[i+1]=prefix[i]+weights[i];
            minW+=gap;minH+=gap;
            static int Room(double extent,double unit)=>Math.Max(1,(int)Math.Floor((extent+1e-6)/unit));
            while(Room(w,minW)*Room(h,minH)<n){minW*=.96;minH*=.96;}
            double target=content?1.45:1.18;
            double Shape(double width,double height,int count)
            {
                if(count==1)return Math.Pow(Math.Log(width/height/target),2);
                int maxCols=Math.Min(Room(width,minW),count);
                int minCols=(count-1)/Room(height,minH)+1;
                double preferred=Math.Sqrt(count*width/(height*target));
                int approx=Math.Min(maxCols,Math.Max(minCols,(int)Math.Round(preferred)));
                double best=double.MaxValue;
                for(int cols=Math.Max(minCols,approx-2);cols<=Math.Min(maxCols,approx+2);cols++)
                {
                    int rows=(count-1)/cols+1;
                    double ratio=width*rows/(height*cols*target);
                    double score=.68*Math.Pow(Math.Log(ratio),2)+.22*(cols*rows-count)/count;
                    best=Math.Min(best,score);
                }
                return best;
            }
            void Split(int start,int end,Rect box)
            {
                if(end-start==1){result[start]=TileSpot.Panel(box,gap);return;}
                int cut=-1;
                double distance=0,score=double.PositiveInfinity;
                bool vertical=false;
                int rows=Room(box.Height,minH),cols=Room(box.Width,minW);
                double total=prefix[end]-prefix[start];
                for(int i=start+1;i<end;i++)
                {
                    int a=i-start,b=end-i;
                    double fraction=(prefix[i]-prefix[start])/total;
                    for(int axis=0;axis<2;axis++)
                    {
                        bool across=axis==0;
                        int count=across?rows:cols;
                        double length=across?box.Width:box.Height,unit=across?minW:minH;
                        double lo=((a-1)/count+1)*unit,hi=length-((b-1)/count+1)*unit;
                        if(lo>hi+1e-6)continue;
                        double position=Math.Min(hi,Math.Max(lo,length*fraction));
                        double penalty=across?
                            Shape(position,box.Height,a)+Shape(length-position,box.Height,b):
                            Shape(box.Width,position,a)+Shape(box.Width,length-position,b);
                        penalty+=Math.Abs(fraction-position/length)*28+Math.Abs(fraction-.5)*.82;
                        if(across!=(box.Width>box.Height))penalty+=.09;
                        if(penalty<score){score=penalty;cut=i;distance=position;vertical=across;}
                    }
                }
                if(cut<0)
                {
                    // 极端浮点舍入时退回原有等比分割，不丢任何项目。
                    var fallback=Partition(weights.Skip(start).Take(end-start).Select(x=>x/total).ToArray(),
                        box.Width,box.Height,false,gap,content);
                    for(int i=start;i<end;i++)
                    {
                        var slot=fallback[i-start].Slot;slot.Offset(box.X,box.Y);
                        result[i]=TileSpot.Panel(slot,gap);
                    }
                    return;
                }
                if(vertical)
                {
                    Split(start,cut,new Rect(box.X,box.Y,distance,box.Height));
                    Split(cut,end,new Rect(box.X+distance,box.Y,box.Width-distance,box.Height));
                }
                else
                {
                    Split(start,cut,new Rect(box.X,box.Y,box.Width,distance));
                    Split(cut,end,new Rect(box.X,box.Y+distance,box.Width,box.Height-distance));
                }
            }
            Split(0,n,new Rect(0,0,w,h));
            return result;
        }
        private static TileSpot[] Partition(double[] shares,double w,double h,bool overview,double gap,bool content)
        {
            int n=shares.Length;
            var slots=new TileSpot[n];
            double minX=0;
            int lead=0;
            // Wide maps intentionally give the first few applications tall,
            // continuous columns. A narrow map drops a column before labels break.
            double target=Math.Max(overview?94:96,Math.Min(145,h*.165));
            int leaders=content?0:overview?2:3;
            while(lead<n-1 && lead<leaders)
            {
                double band=shares[lead]*w;
                double reserve=Math.Max(93,Math.Sqrt(n-lead-1)*54);
                if(w-minX-band<reserve)break;
                if(band<target && (lead!=0 || band<76))break;
                if(lead>0 && shares[lead]<(overview?.19:.096))break;
                slots[lead]=TileSpot.Panel(new Rect(minX,0,band,h),gap);
                minX+=band;
                lead++;
            }
            Split(lead,n,new Rect(minX,0,Math.Max(0,w-minX),h));
            return slots;

            void Split(int start,int end,Rect box)
            {
                int number=end-start;
                if(number<=0)return;
                if(number==1)
                {
                    slots[start]=TileSpot.Panel(box, Math.Min(gap,Math.Min(box.Width,box.Height)*.17));
                    return;
                }
                double total=0;
                for(int i=start;i<end;i++)total+=shares[i];
                // Balance the worst shape first, preserving reading order.
                int cut=start+1;double f=.5,best=double.PositiveInfinity,accum=0;
                bool vertical=box.Width>box.Height;
                for(int i=start+1;i<end;i++)
                {
                    accum+=shares[i-1];
                    double split=accum/total;
                    for(int k=0;k<2;k++)
                    {
                        bool v=k==0;
                        double w1=v?box.Width*split:box.Width, h1=v?box.Height:box.Height*split;
                        double w2=v?box.Width-w1:box.Width, h2=v?box.Height:box.Height-h1;
                        double p=Shape(w1,h1,i-start)+Shape(w2,h2,end-i)+Math.Abs(.5-split)*.66;
                        if(v==(box.Width>box.Height))p-=.20;
                        if(number>=4 && i-start==1 && split<.2)p+=.65;
                        if(p<best){best=p;cut=i;f=split;vertical=v;}
                    }
                }
                if(vertical)
                {
                    double left=box.Width*f;
                    Split(start,cut,new Rect(box.X,box.Y,left,box.Height));
                    Split(cut,end,new Rect(box.X+left,box.Y,box.Width-left,box.Height));
                }
                else
                {
                    double top=box.Height*f;
                    Split(start,cut,new Rect(box.X,box.Y,box.Width,top));
                    Split(cut,end,new Rect(box.X,box.Y+top,box.Width,box.Height-top));
                }
            }
            double Shape(double width,double height,int children)
            {
                double penalty=double.PositiveInfinity;
                for(int cols=1;cols<=children;cols++)
                {
                    int rows=(children+cols-1)/cols;
                    double cellW=width/cols,cellH=height/rows;
                    double log=Math.Log(Math.Max(.001,cellW/Math.Max(1,cellH))/(content?1.45:1.14));
                    double small=Math.Max(0,Math.Min(overview?96:76,Math.Sqrt(w*h/n)*.53)-Math.Min(cellW,cellH));
                    double score=log*log + small*small*.0025 + (cols*rows-children)*.07;
                    penalty=Math.Min(penalty,score);
                }
                return penalty;
            }
        }
    }
}

