using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace SpaceManager
{
    internal readonly struct TileSpot
    {
        public readonly Rect Slot;
        public readonly Rect Square;
        public readonly bool Rectangle;
        private TileSpot(Rect slot,Rect body)
        {
            Slot=slot;
            Square=body;
            Rectangle=true;
        }
        internal static TileSpot Panel(Rect slot,double gap)
        {
            var body=slot;
            body.Inflate(-gap*.5,-gap*.5);
            return new TileSpot(slot,body);
        }
    }

}

