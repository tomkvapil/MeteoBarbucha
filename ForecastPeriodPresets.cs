using System;
using System.Collections.Generic;
using System.Globalization;

namespace MeteoSrazky
{
    public class ForecastPresetItem
    {
        public string Label { get; set; }
        public Func<DateTime, Tuple<DateTime, DateTime>> RangeFactory { get; set; }

        public ForecastPresetItem(string label, Func<DateTime, Tuple<DateTime, DateTime>> rangeFactory)
        {
            Label = label;
            RangeFactory = rangeFactory;
        }

        public override string ToString()
        {
            return Label;
        }
    }

    public class ForecastPresetGroup
    {
        public string Name { get; set; }
        public List<ForecastPresetItem> Items { get; set; }

        public ForecastPresetGroup(string name, List<ForecastPresetItem> items)
        {
            Name = name;
            Items = items;
        }

        public override string ToString()
        {
            return Name;
        }
    }

    public static class ForecastPeriodPresets
    {
        private static int GetIconAfternoonEndHour(DateTime targetDay)
        {
            return (targetDay.Month >= 4 && targetDay.Month <= 9) ? 17 : 16;
        }

        public static List<ForecastPresetGroup> GetGroups()
        {
            return new List<ForecastPresetGroup>
            {
                new ForecastPresetGroup("Ranní", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem("Dnes (06:00 – 22:00)", d => Tuple.Create(d.AddHours(6), d.AddHours(22))),
                    new ForecastPresetItem("Noc (22:00 – 07:00 zítra)", d => Tuple.Create(d.AddHours(22), d.AddDays(1).AddHours(7))),
                    new ForecastPresetItem("Zítra (07:00 – 00:00)", d => Tuple.Create(d.AddDays(1).AddHours(7), d.AddDays(2)))
                }),
                new ForecastPresetGroup("Odpolední", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem("Odpoledne (12:00 – 22:00)", d => Tuple.Create(d.AddHours(12), d.AddHours(22))),
                    new ForecastPresetItem("Noc (22:00 – 07:00 zítra)", d => Tuple.Create(d.AddHours(22), d.AddDays(1).AddHours(7))),
                    new ForecastPresetItem("Zítra (07:00 – 00:00)", d => Tuple.Create(d.AddDays(1).AddHours(7), d.AddDays(2)))
                }),
                new ForecastPresetGroup("Střednědobá", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem("Den 1 (+2 dny: 00:00 – 00:00)", d => Tuple.Create(d.AddDays(2), d.AddDays(3))),
                    new ForecastPresetItem("Den 2 (+3 dny: 00:00 – 00:00)", d => Tuple.Create(d.AddDays(3), d.AddDays(4))),
                    new ForecastPresetItem("Den 3 (+4 dny: 00:00 – 00:00)", d => Tuple.Create(d.AddDays(4), d.AddDays(5)))
                }),
                new ForecastPresetGroup("Večerní", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem("Večer / noc (18:00 – 07:00 zítra)", d => Tuple.Create(d.AddHours(18), d.AddDays(1).AddHours(7))),
                    new ForecastPresetItem("Zítra (07:00 – 00:00)", d => Tuple.Create(d.AddDays(1).AddHours(7), d.AddDays(2)))
                }),
                new ForecastPresetGroup("Ikonky", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem("Dnes ráno (05:00 – 08:00)", d => Tuple.Create(d.AddHours(5), d.AddHours(8))),
                    new ForecastPresetItem("Dnes odpoledne (12:00 – 16/17:00)", d => Tuple.Create(d.AddHours(12), d.AddHours(GetIconAfternoonEndHour(d)))),
                    new ForecastPresetItem("Zítra ráno (05:00 – 08:00)", d => Tuple.Create(d.AddDays(1).AddHours(5), d.AddDays(1).AddHours(8))),
                    new ForecastPresetItem("Zítra odpoledne (12:00 – 16/17:00)", d => Tuple.Create(d.AddDays(1).AddHours(12), d.AddDays(1).AddHours(GetIconAfternoonEndHour(d.AddDays(1))))),
                    new ForecastPresetItem("Pozítří ráno (05:00 – 08:00)", d => Tuple.Create(d.AddDays(2).AddHours(5), d.AddDays(2).AddHours(8))),
                    new ForecastPresetItem("Pozítří odpoledne (12:00 – 16/17:00)", d => Tuple.Create(d.AddDays(2).AddHours(12), d.AddDays(2).AddHours(GetIconAfternoonEndHour(d.AddDays(2)))))
                }),
                new ForecastPresetGroup("Silnice — Večerní", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem("1/3 (22:00 dnes – 01:00 zítra)", d => Tuple.Create(d.AddHours(22), d.AddDays(1).AddHours(1))),
                    new ForecastPresetItem("2/3 (01:00 – 04:00 zítra)", d => Tuple.Create(d.AddDays(1).AddHours(1), d.AddDays(1).AddHours(4))),
                    new ForecastPresetItem("3/3 (04:00 – 07:00 zítra)", d => Tuple.Create(d.AddDays(1).AddHours(4), d.AddDays(1).AddHours(7)))
                }),
                new ForecastPresetGroup("Silnice — Noční", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem("1/3 (04:00 – 07:00 zítra)", d => Tuple.Create(d.AddDays(1).AddHours(4), d.AddDays(1).AddHours(7))),
                    new ForecastPresetItem("2/3 (07:00 – 10:00 zítra)", d => Tuple.Create(d.AddDays(1).AddHours(7), d.AddDays(1).AddHours(10))),
                    new ForecastPresetItem("3/3 (10:00 – 13:00 zítra)", d => Tuple.Create(d.AddDays(1).AddHours(10), d.AddDays(1).AddHours(13)))
                }),
                new ForecastPresetGroup("Silnice — Ranní", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem("1/3 (10:00 – 13:00 dnes)", d => Tuple.Create(d.AddHours(10), d.AddHours(13))),
                    new ForecastPresetItem("2/3 (13:00 – 16:00 dnes)", d => Tuple.Create(d.AddHours(13), d.AddHours(16))),
                    new ForecastPresetItem("3/3 (16:00 – 19:00 dnes)", d => Tuple.Create(d.AddHours(16), d.AddHours(19)))
                }),
                new ForecastPresetGroup("Silnice — Odpolední", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem("1/3 (16:00 – 19:00 dnes)", d => Tuple.Create(d.AddHours(16), d.AddHours(19))),
                    new ForecastPresetItem("2/3 (19:00 – 22:00 dnes)", d => Tuple.Create(d.AddHours(19), d.AddHours(22))),
                    new ForecastPresetItem("3/3 (22:00 dnes – 01:00 zítra)", d => Tuple.Create(d.AddHours(22), d.AddDays(1).AddHours(1)))
                }),
                new ForecastPresetGroup("Silnice — Střednědobé", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem("Noc (22:00 dnes – 07:00 zítra)", d => Tuple.Create(d.AddHours(22), d.AddDays(1).AddHours(7))),
                    new ForecastPresetItem("Zítra (07:00 – 00:00)", d => Tuple.Create(d.AddDays(1).AddHours(7), d.AddDays(2))),
                    new ForecastPresetItem("Pozítří (+2 dny: 00:00 – 00:00)", d => Tuple.Create(d.AddDays(2), d.AddDays(3))),
                    new ForecastPresetItem("Popozítří (+3 dny: 00:00 – 00:00)", d => Tuple.Create(d.AddDays(3), d.AddDays(4)))
                })
            };
        }

        public static string FormatRangePreview(DateTime start, DateTime end)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0:dd.MM. HH:00} – {1:dd.MM. HH:00} ({2:0} h)",
                start, end, (end - start).TotalHours);
        }

        public static List<Tuple<DateTime, DateTime>> GetAllDistinctRanges(DateTime baseDay)
        {
            var seen = new HashSet<string>();
            var list = new List<Tuple<DateTime, DateTime>>();
            foreach (var grp in GetGroups())
            {
                foreach (var item in grp.Items)
                {
                    if (item.RangeFactory == null) continue;
                    var range = item.RangeFactory(baseDay);
                    string key = range.Item1.ToString("yyyyMMddHH", CultureInfo.InvariantCulture) + "-" +
                                 range.Item2.ToString("yyyyMMddHH", CultureInfo.InvariantCulture);
                    if (seen.Add(key))
                        list.Add(range);
                }
            }
            return list;
        }

        public static Tuple<DateTime, DateTime> GetFullEnvelope(DateTime baseDay)
        {
            DateTime minStart = DateTime.MaxValue;
            DateTime maxEnd = DateTime.MinValue;
            foreach (var r in GetAllDistinctRanges(baseDay))
            {
                if (r.Item1 < minStart) minStart = r.Item1;
                if (r.Item2 > maxEnd) maxEnd = r.Item2;
            }
            if (minStart == DateTime.MaxValue || maxEnd <= minStart)
                return Tuple.Create(baseDay.AddHours(5), baseDay.AddDays(5));
            return Tuple.Create(minStart, maxEnd);
        }
    }
}
