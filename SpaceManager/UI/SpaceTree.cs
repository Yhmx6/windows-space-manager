using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SpaceManager
{

    // A leaf belongs to exactly one bucket at each level of a single disk.
    // Source is an AppRow or FileRow and is intentionally absent from groups.
    internal sealed class SpaceLeaf
    {
        internal string Mark
        {
            get
            {
                string text = (Name ?? "").Trim();
                foreach (var prefix in new[] { "Microsoft ", "Windows ", "Adobe ", "Google ", "Autodesk " })
                    if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && text.Length > prefix.Length)
                    {
                        text = text.Substring(prefix.Length).Trim();
                        break;
                    }
                if (text.Length == 0) return "?";
                var first = StringInfo.GetNextTextElement(text).ToUpperInvariant();
                if (text[0] > 127 || text.Length < 2) return first;
                var words = text.Split(new[] { ' ', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length > 1 && words[1][0] < 128 && char.IsLetter(words[1][0]))
                    return first + char.ToUpperInvariant(words[1][0]);
                return char.IsLetter(text[1]) && text[1] < 128 ? first + char.ToLowerInvariant(text[1]) : first;
            }
        }
        public string Id, Name, Category, Subcategory;
        public long? Bytes;
        public bool Partial;
        public object Source;
        internal string Origin = ""; // 全机视图只保存原卷身份，不能用于文件操作。
        internal string OriginLabel = "";
        // 仅供规范化产品取图。容量、目录和交互仍使用当前卷原有的 Source。
        internal Snapshot ArtworkCatalog;
        public bool Match = true;
        public AppRow App => Source as AppRow;
        public FileRow File => Source as FileRow;
        public static SpaceLeaf FromApp(AppRow row, bool match)
        {
            return new SpaceLeaf
            {
                Id = row.Id, Name = row.Name, Category = row.Purpose.Name, Subcategory = row.Purpose.Subtitle,
                Bytes = row.Bytes, Partial = row.App.HasGap(row.VolumeId), Source = row, Match = match
            };
        }
    }

    internal sealed class SpaceNode
    {
        public readonly string Key;
        public readonly string Name;
        public readonly SpaceLeaf[] Items;
        public readonly long? Bytes;
        public readonly bool Partial;
        public readonly string Category;
        public bool IsGroup => Leaf == null;
        public readonly SpaceLeaf Leaf;
        public int Matches => Items.Count(i => i.Match);
        public string Amount => Bytes.HasValue ? (Partial ? "≥ " : "") + Info.Bytes(Bytes) : "待核实";
        public readonly List<SpaceNode> Children = new List<SpaceNode>();
        public bool Contains(string id) => id != null && Items.Any(i => Info.CI.Equals(i.Id, id));

        private SpaceNode(string key, string name, SpaceLeaf[] items, bool leaf = false)
        {
            Key = key;
            Name = name;
            Items = items;
            Leaf = leaf ? items[0] : null;
            if (items.Length > 0 && items.All(i => i.Category == items[0].Category))
                Category = items[0].Category;
            long total = 0;
            bool known = false;
            foreach (var item in items)
            {
                Partial |= item.Partial || !item.Bytes.HasValue;
                if (!item.Bytes.HasValue)
                    continue;
                if (item.Bytes.Value > long.MaxValue - total)
                {
                    Partial = true;
                    total = long.MaxValue;
                }
                else
                    total += Math.Max(0, item.Bytes.Value);
                known = true;
            }
            if (known)
                Bytes = total;
        }
        public static SpaceNode One(SpaceLeaf item) => new SpaceNode("id:" + item.Id,item.Name,new[] {item},true);
        internal static SpaceNode Group(string key,string name,IEnumerable<SpaceLeaf> entries)
        {
            return new SpaceNode(key,name,entries.OrderByDescending(i=>i.Bytes).ThenBy(i=>i.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(i=>i.Id,Info.CI).ToArray());
        }
        public SpaceNode Follow(List<string> path)
        {
            SpaceNode node = this;
            for (int i = 0; i < path.Count; i++)
            {
                var target = path[i];
                var next = node.Children.Find(c => c.Key == target && c.IsGroup);
                if (next == null)
                {
                    path.RemoveRange(i, path.Count - i);
                    break;
                }
                node = next;
            }
            return node;
        }
        public string Trail(List<string> path)
        {
            var labels = new List<string> { Name };
            var n = this;
            foreach (var key in path)
            {
                n = n.Children.FirstOrDefault(c => c.Key == key);
                if (n == null)
                    break;
                labels.Add(n.Name);
            }
            return string.Join("  ›  ", labels);
        }
    }

}

