using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace XCraft.Core
{
    internal sealed class HelpTopic
    {
        public int Level { get; set; }
        public string Title { get; set; }
        public string Keywords { get; set; }
        public List<string> Steps { get; set; }
    }

    internal static class HelpLibrary
    {
        internal static readonly string[] Levels = { "入门", "基础", "进阶", "高级" };

        internal static IReadOnlyList<HelpTopic> Read()
        {
            using (var stream = typeof(HelpLibrary).Assembly.GetManifestResourceStream("XCraft.Data.help.json"))
            {
                if (stream == null) throw new InvalidDataException("程序内置的帮助库无法读取。");
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return Json.Ser.Deserialize<List<HelpTopic>>(reader.ReadToEnd())
                        .Where(topic => topic.Level >= 0 && topic.Level < Levels.Length &&
                            !string.IsNullOrWhiteSpace(topic.Title) && topic.Steps?.Count > 0)
                        .OrderBy(topic => topic.Level).ToList();
                }
            }
        }
    }
}
