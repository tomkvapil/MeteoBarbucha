using System;
using System.Collections.Generic;
using System.Globalization;

namespace MeteoBarbucha.Core.Physics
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
        private static readonly string[] CzechDayShort = { "ne", "po", "út", "st", "čt", "pá", "so" };

        private static int GetIconAfternoonEndHour(DateTime targetDay)
        {
            return (targetDay.Month >= 4 && targetDay.Month <= 9) ? 17 : 16;
        }

        public static string FormatCzechDayDate(DateTime dt)
        {
            return CzechDayShort[(int)dt.DayOfWeek] + " " + dt.ToString("dd.MM.", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Converts a half-open hourly interval [start, exclusiveEnd) to the inclusive last hour
        /// (cleanEnd = exclusiveEnd.AddHours(-1)) so adjacent shift windows have zero +1h overlap.
        /// </summary>
        public static DateTime GetInclusiveLastHour(DateTime start, DateTime exclusiveEnd)
        {
            if (exclusiveEnd <= start)
                return start;
            return exclusiveEnd.AddHours(-1);
        }

        /// <summary>
        /// Enumerates exact hourly timestamps belonging to the half-open interval [start, exclusiveEnd).
        /// For example, [06:00, 22:00) produces exactly 16 hourly timestamps (06:00 .. 21:00).
        /// </summary>
        public static List<DateTime> GetHalfOpenHourlySteps(DateTime start, DateTime exclusiveEnd)
        {
            var steps = new List<DateTime>();
            DateTime cleanStart = new DateTime(start.Year, start.Month, start.Day, start.Hour, 0, 0, start.Kind);
            DateTime cleanEnd = GetInclusiveLastHour(cleanStart, exclusiveEnd);
            for (DateTime dt = cleanStart; dt <= cleanEnd && dt < exclusiveEnd; dt = dt.AddHours(1))
            {
                steps.Add(dt);
            }
            return steps;
        }

        private static DateTime ResolveMorningBaseDay(DateTime nowLocal, out bool shiftedNextDay)
        {
            // Odpoledne/večer před půlnocí (od 14:00) směna připravuje Ranní na zítra (+1 den);
            // po půlnoci (00:00–13:59) platí aktuální kalendářní den.
            shiftedNextDay = nowLocal.Hour >= 14;
            return shiftedNextDay ? nowLocal.Date.AddDays(1) : nowLocal.Date;
        }

        private static DateTime ResolveNightRoadBaseDay(DateTime nowLocal, out bool shiftedNextDay)
        {
            // Večer před půlnocí (od 13:00 do 23:59) noční směna připravuje Silnice — Noční na +1 den (04–13h);
            // po půlnoci (00:00–12:59) platí aktuální den (dnes 04–13h).
            shiftedNextDay = nowLocal.Hour >= 13;
            return shiftedNextDay ? nowLocal.Date.AddDays(1) : nowLocal.Date;
        }

        public static List<ForecastPresetGroup> GetGroups()
        {
            return GetGroups(DateTime.Now);
        }

        public static List<ForecastPresetGroup> GetGroups(DateTime nowLocal)
        {
            DateTime today = nowLocal.Date;

            bool ranniShift;
            DateTime ranniDay = ResolveMorningBaseDay(nowLocal, out ranniShift);
            string ranniTag = ranniShift ? " [+1d]" : "";

            bool nocSilShift;
            DateTime nocSilDay = ResolveNightRoadBaseDay(nowLocal, out nocSilShift);
            string nocSilTag = nocSilShift ? " [+1d]" : "";

            return new List<ForecastPresetGroup>
            {
                new ForecastPresetGroup("Ranní", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem(
                        "Den — " + FormatCzechDayDate(ranniDay) + " (06–22h)" + ranniTag,
                        n => { bool sh; DateTime b = ResolveMorningBaseDay(n, out sh); return Tuple.Create(b.AddHours(6), b.AddHours(22)); }),
                    new ForecastPresetItem(
                        "Noc — " + FormatCzechDayDate(ranniDay) + " 22h – " + FormatCzechDayDate(ranniDay.AddDays(1)) + " 07h" + ranniTag,
                        n => { bool sh; DateTime b = ResolveMorningBaseDay(n, out sh); return Tuple.Create(b.AddHours(22), b.AddDays(1).AddHours(7)); }),
                    new ForecastPresetItem(
                        "Další den — " + FormatCzechDayDate(ranniDay.AddDays(1)) + " (07–00h)" + ranniTag,
                        n => { bool sh; DateTime b = ResolveMorningBaseDay(n, out sh); return Tuple.Create(b.AddDays(1).AddHours(7), b.AddDays(2)); })
                }),
                new ForecastPresetGroup("Odpolední", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem(
                        "Odpoledne — " + FormatCzechDayDate(today) + " (12–22h)",
                        n => Tuple.Create(n.Date.AddHours(12), n.Date.AddHours(22))),
                    new ForecastPresetItem(
                        "Noc — " + FormatCzechDayDate(today) + " 22h – " + FormatCzechDayDate(today.AddDays(1)) + " 07h",
                        n => Tuple.Create(n.Date.AddHours(22), n.Date.AddDays(1).AddHours(7))),
                    new ForecastPresetItem(
                        "Zítra — " + FormatCzechDayDate(today.AddDays(1)) + " (07–00h)",
                        n => Tuple.Create(n.Date.AddDays(1).AddHours(7), n.Date.AddDays(2)))
                }),
                new ForecastPresetGroup("Střednědobá", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem(
                        "Den 1 (+2d) — " + FormatCzechDayDate(today.AddDays(2)) + " (00–00h)",
                        n => Tuple.Create(n.Date.AddDays(2), n.Date.AddDays(3))),
                    new ForecastPresetItem(
                        "Den 2 (+3d) — " + FormatCzechDayDate(today.AddDays(3)) + " (00–00h)",
                        n => Tuple.Create(n.Date.AddDays(3), n.Date.AddDays(4))),
                    new ForecastPresetItem(
                        "Den 3 (+4d) — " + FormatCzechDayDate(today.AddDays(4)) + " (00–00h)",
                        n => Tuple.Create(n.Date.AddDays(4), n.Date.AddDays(5)))
                }),
                new ForecastPresetGroup("Večerní", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem(
                        "Večer/noc — " + FormatCzechDayDate(today) + " 18h – " + FormatCzechDayDate(today.AddDays(1)) + " 07h",
                        n => Tuple.Create(n.Date.AddHours(18), n.Date.AddDays(1).AddHours(7))),
                    new ForecastPresetItem(
                        "Zítra — " + FormatCzechDayDate(today.AddDays(1)) + " (07–00h)",
                        n => Tuple.Create(n.Date.AddDays(1).AddHours(7), n.Date.AddDays(2)))
                }),
                new ForecastPresetGroup("Ikonky", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem(
                        "Ráno — " + FormatCzechDayDate(today) + " (05–08h)",
                        n => Tuple.Create(n.Date.AddHours(5), n.Date.AddHours(8))),
                    new ForecastPresetItem(
                        "Odpoledne — " + FormatCzechDayDate(today) + " (12–" + GetIconAfternoonEndHour(today) + "h)",
                        n => Tuple.Create(n.Date.AddHours(12), n.Date.AddHours(GetIconAfternoonEndHour(n.Date)))),
                    new ForecastPresetItem(
                        "Ráno — " + FormatCzechDayDate(today.AddDays(1)) + " (05–08h)",
                        n => Tuple.Create(n.Date.AddDays(1).AddHours(5), n.Date.AddDays(1).AddHours(8))),
                    new ForecastPresetItem(
                        "Odpoledne — " + FormatCzechDayDate(today.AddDays(1)) + " (12–" + GetIconAfternoonEndHour(today.AddDays(1)) + "h)",
                        n => Tuple.Create(n.Date.AddDays(1).AddHours(12), n.Date.AddDays(1).AddHours(GetIconAfternoonEndHour(n.Date.AddDays(1))))),
                    new ForecastPresetItem(
                        "Ráno — " + FormatCzechDayDate(today.AddDays(2)) + " (05–08h)",
                        n => Tuple.Create(n.Date.AddDays(2).AddHours(5), n.Date.AddDays(2).AddHours(8))),
                    new ForecastPresetItem(
                        "Odpoledne — " + FormatCzechDayDate(today.AddDays(2)) + " (12–" + GetIconAfternoonEndHour(today.AddDays(2)) + "h)",
                        n => Tuple.Create(n.Date.AddDays(2).AddHours(12), n.Date.AddDays(2).AddHours(GetIconAfternoonEndHour(n.Date.AddDays(2))))),
                    new ForecastPresetItem(
                        "Ráno — " + FormatCzechDayDate(today.AddDays(3)) + " (05–08h)",
                        n => Tuple.Create(n.Date.AddDays(3).AddHours(5), n.Date.AddDays(3).AddHours(8))),
                    new ForecastPresetItem(
                        "Odpoledne — " + FormatCzechDayDate(today.AddDays(3)) + " (12–" + GetIconAfternoonEndHour(today.AddDays(3)) + "h)",
                        n => Tuple.Create(n.Date.AddDays(3).AddHours(12), n.Date.AddDays(3).AddHours(GetIconAfternoonEndHour(n.Date.AddDays(3)))))
                }),
                new ForecastPresetGroup("Silnice — Večerní", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem(
                        "1/3 — " + FormatCzechDayDate(today) + " 22h – " + FormatCzechDayDate(today.AddDays(1)) + " 01h",
                        n => Tuple.Create(n.Date.AddHours(22), n.Date.AddDays(1).AddHours(1))),
                    new ForecastPresetItem(
                        "2/3 — " + FormatCzechDayDate(today.AddDays(1)) + " (01–04h)",
                        n => Tuple.Create(n.Date.AddDays(1).AddHours(1), n.Date.AddDays(1).AddHours(4))),
                    new ForecastPresetItem(
                        "3/3 — " + FormatCzechDayDate(today.AddDays(1)) + " (04–07h)",
                        n => Tuple.Create(n.Date.AddDays(1).AddHours(4), n.Date.AddDays(1).AddHours(7)))
                }),
                new ForecastPresetGroup("Silnice — Noční", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem(
                        "1/3 — " + FormatCzechDayDate(nocSilDay) + " (04–07h)" + nocSilTag,
                        n => { bool sh; DateTime b = ResolveNightRoadBaseDay(n, out sh); return Tuple.Create(b.AddHours(4), b.AddHours(7)); }),
                    new ForecastPresetItem(
                        "2/3 — " + FormatCzechDayDate(nocSilDay) + " (07–10h)" + nocSilTag,
                        n => { bool sh; DateTime b = ResolveNightRoadBaseDay(n, out sh); return Tuple.Create(b.AddHours(7), b.AddHours(10)); }),
                    new ForecastPresetItem(
                        "3/3 — " + FormatCzechDayDate(nocSilDay) + " (10–13h)" + nocSilTag,
                        n => { bool sh; DateTime b = ResolveNightRoadBaseDay(n, out sh); return Tuple.Create(b.AddHours(10), b.AddHours(13)); })
                }),
                new ForecastPresetGroup("Silnice — Ranní", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem(
                        "1/3 — " + FormatCzechDayDate(today) + " (10–13h)",
                        n => Tuple.Create(n.Date.AddHours(10), n.Date.AddHours(13))),
                    new ForecastPresetItem(
                        "2/3 — " + FormatCzechDayDate(today) + " (13–16h)",
                        n => Tuple.Create(n.Date.AddHours(13), n.Date.AddHours(16))),
                    new ForecastPresetItem(
                        "3/3 — " + FormatCzechDayDate(today) + " (16–19h)",
                        n => Tuple.Create(n.Date.AddHours(16), n.Date.AddHours(19)))
                }),
                new ForecastPresetGroup("Silnice — Odpolední", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem(
                        "1/3 — " + FormatCzechDayDate(today) + " (16–19h)",
                        n => Tuple.Create(n.Date.AddHours(16), n.Date.AddHours(19))),
                    new ForecastPresetItem(
                        "2/3 — " + FormatCzechDayDate(today) + " (19–22h)",
                        n => Tuple.Create(n.Date.AddHours(19), n.Date.AddHours(22))),
                    new ForecastPresetItem(
                        "3/3 — " + FormatCzechDayDate(today) + " 22h – " + FormatCzechDayDate(today.AddDays(1)) + " 01h",
                        n => Tuple.Create(n.Date.AddHours(22), n.Date.AddDays(1).AddHours(1)))
                }),
                new ForecastPresetGroup("Silnice — Střednědobé", new List<ForecastPresetItem>
                {
                    new ForecastPresetItem(
                        "Noc — " + FormatCzechDayDate(today) + " 22h – " + FormatCzechDayDate(today.AddDays(1)) + " 07h",
                        n => Tuple.Create(n.Date.AddHours(22), n.Date.AddDays(1).AddHours(7))),
                    new ForecastPresetItem(
                        "Zítra — " + FormatCzechDayDate(today.AddDays(1)) + " (07–00h)",
                        n => Tuple.Create(n.Date.AddDays(1).AddHours(7), n.Date.AddDays(2))),
                    new ForecastPresetItem(
                        "Pozítří — " + FormatCzechDayDate(today.AddDays(2)) + " (00–00h)",
                        n => Tuple.Create(n.Date.AddDays(2), n.Date.AddDays(3))),
                    new ForecastPresetItem(
                        "Popozítří — " + FormatCzechDayDate(today.AddDays(3)) + " (00–00h)",
                        n => Tuple.Create(n.Date.AddDays(3), n.Date.AddDays(4)))
                })
            };
        }

        public static string FormatRangePreview(DateTime start, DateTime end)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0} {1:HH:00} – {2} {3:HH:00} ({4:0} h)",
                FormatCzechDayDate(start), start, FormatCzechDayDate(end), end, (end - start).TotalHours);
        }

        public static List<Tuple<DateTime, DateTime>> GetAllDistinctRanges(DateTime nowLocal)
        {
            var seen = new HashSet<string>();
            var list = new List<Tuple<DateTime, DateTime>>();
            foreach (var grp in GetGroups(nowLocal))
            {
                foreach (var item in grp.Items)
                {
                    if (item.RangeFactory == null) continue;
                    var range = item.RangeFactory(nowLocal);
                    string key = range.Item1.ToString("yyyyMMddHH", CultureInfo.InvariantCulture) + "-" +
                                 range.Item2.ToString("yyyyMMddHH", CultureInfo.InvariantCulture);
                    if (seen.Add(key))
                        list.Add(range);
                }
            }
            return list;
        }

        public static Tuple<DateTime, DateTime> GetFullEnvelope(DateTime nowLocal)
        {
            DateTime minStart = DateTime.MaxValue;
            DateTime maxEnd = DateTime.MinValue;
            foreach (var r in GetAllDistinctRanges(nowLocal))
            {
                if (r.Item1 < minStart) minStart = r.Item1;
                if (r.Item2 > maxEnd) maxEnd = r.Item2;
            }
            if (minStart == DateTime.MaxValue || maxEnd <= minStart)
                return Tuple.Create(nowLocal.Date.AddHours(4), nowLocal.Date.AddDays(5));
            return Tuple.Create(minStart, maxEnd);
        }
    }
}
