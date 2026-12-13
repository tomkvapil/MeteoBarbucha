using System;
using System.Drawing;
using System.Windows.Forms;

namespace MeteoSrazky
{
    public class HelpDialog : Form
    {
        public HelpDialog()
        {
            Text = "Návod k použití — MeteoBarbucha ČR";
            Size = new Size(860, 700);
            MinimumSize = new Size(660, 500);
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 9.5f);
            BackColor = Color.White;

            var rtb = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = Color.White,
                Padding = new Padding(16),
                ScrollBars = RichTextBoxScrollBars.Vertical
            };

            PopulateContent(rtb);

            var bottomPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 52,
                BackColor = Color.FromArgb(241, 245, 249)
            };

            var btnClose = new Button
            {
                Text = "Zavřít návod",
                Size = new Size(130, 34),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(bottomPanel.Width - 148, 9),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.Click += (s, e) => Close();
            bottomPanel.Controls.Add(btnClose);

            var wrapper = new Panel { Dock = DockStyle.Fill, Padding = new Padding(18, 14, 18, 10) };
            wrapper.Controls.Add(rtb);

            Controls.Add(wrapper);
            Controls.Add(bottomPanel);
        }

        private static void PopulateContent(RichTextBox rtb)
        {
            AppendHeading(rtb, "MeteoBarbucha ČR (v" + UpdateService.CurrentVersion + ") — Návod k použití", 15f);
            AppendText(rtb, "Aplikace slouží jako multi-modelový analyzátor předpovědí pro meteorology. Vyhodnocuje 14 krajů i všech 206 ORP v ČR napříč otevřenými zdroji (Open-Meteo, MET Norway, Bright Sky DWD) i Meteologix API.\n\n");

            AppendHeading(rtb, "1. Rychlý postup, modely okolních států a šetrný start", 11.5f);
            AppendText(rtb,
                "1) Po spuštění nejsou záměrně zaškrtnuty žádné modely a nic se nestahuje, aby se šetřily limity otevřených API.\n" +
                "2) Modely jsou přehledně rozděleny na lokální a středoevropské modely (ALADIN CZ, ALADIN Stř. Evropa 2 km pro doménu ČR/SK/PL/AT/DE, rakouský GeoSphere C-LAEF 1 km, německé DWD ICON-D2 / ICON-D2 RUC / ICON-EU, HARMONIE-AROME Evropa, ARPEGE) a globální/alternativní (ECMWF, GFS, GEM, UKMO, JMA, polský IMGW COSMO 7 km přes přímý GRIB1 dekodér v Alternativních zdrojích, MET Norway, Bright Sky).\n" +
                "   • Polský model IMGW COSMO (GRIB1): Vzhledem k velikosti zdrojových GRIB1 souborů (~154 MB / hodinu) používá výchozí řídký krok po 6 hodinách (~0,6–1,2 GB / běh). V okně ⚙ Nastavení lze s varováním přepnout i na hodinový krok po 1 h. Surové GRIB1 soubory se ihned po dekódování všech parametrů mažou a v cache zůstávají jen kompaktní dekódovaná data pro ČR — přepnutí na jiný parametr je pak okamžité bez dalšího stahování.\n" +
                "3) Vlevo dole pod tlačítky najdete panel „Data stažených modelů“ (zobrazení data/času běhu, živý průběh a rychlost stahování v MB/s, tlačítko „↻ Vynutit aktualizaci dat“ a odkaz na přehled běhů v ⚙ Nastavení).\n" +
                "4) Zaškrtněte požadované modely nebo klikněte na rychlou předvolbu (Hi-Res, Okolní státy, Globální, Alt. zdroje, Vše) a stiskněte „Stáhnout data a spočítat“.\n" +
                "   • Jakmile proběhne první stažení, každá další změna parametru již automaticky načte data pro vybrané modely.\n" +
                "4) Všechna období v režimu „Horizont dopředu“ začínají od aktuální celé hodiny (+24 až +168 h), takže se data porovnávají nad identickým časovým úsekem.\n" +
                "   • Režim „Předpovědi“ nabízí předvolené směnové úseky (Ranní, Odpolední, Střednědobá, Večerní, Ikonky s automatickým prodloužením do 17 h od dubna do září a kompletní sekce Silnice). Při stažení v tomto režimu se jedním dotazem přednačtou do mezipaměti všechny časové úseky z Předpovědí a přepínání mezi nimi je okamžité.\n" +
                "5) Výpočet za kraj / ORP podporuje Průměr, Maximum, Minimum i hodnotu ve správním městě. Kraje mají přehledné 2písmenné zkratky (PH, SC, JC, PL, KV, UL, LB, HK, PA, VY, JM, OL, ZL, MS).\n\n");

            AppendHeading(rtb, "2. Sluneční svit (%), Vítr (m/s, km/h), Výstrahy, Shoda a Rolování map", 11.5f);
            AppendText(rtb,
                "• Sluneční svit (%): Vyjadřuje relativní trvání slunečního svitu (0–100 %) za zvolený časový úsek vzhledem k astronomicky možné délce dne nad obzorem v dané lokalitě a období (v noci 0 %). Tabulky krajů i ORP uvádějí přehledná procenta; mapy vykreslují barevnou škálu od zatažené šedé po sluneční zlatou doplněnou o meteorologické symboly (zataženo / polojasno / zářící slunce ☀) a pod kurzorem zobrazují i přesný počet hodin svitu ze světlé části dne.\n" +
                "• Vítr a nárazy větru: Výchozí jednotkou je m/s s možností okamžitého přepnutí na km/h vedle výběru parametru. Mapy větru vykreslují standardní meteorologické praporky směru a rychlosti větru.\n" +
                "• Výstraha ≥ / ≤: Automaticky se zapíná pouze u parametrů UTCI (Max. tepelná i Min. chladová zátěž); u oblačnosti je výstraha vypnutá. Pro ostatní parametry (srážky, sluneční svit, vítr, sníh, teploty, CAPE, zimní a silniční jevy) ji lze kdykoli zapnout ručně nebo přes tlačítko „Prahy ČHMÚ ▾“.\n" +
                "• Plynulé rolování a lupa v záložkách Mapy ČR a Výběr oblast: Kolečko myši v přehledu více map plynule roluje stránkou bez přeskakování řádků; v záložce Výběr oblast přibližuje synchronizovanou lupu kombinace Ctrl + kolečko (nebo tlačítka Lupa + / − a klávesy + / −).\n\n");

            AppendHeading(rtb, "3. Zimní silniční index, Termodiagram, Porovnání běhů a Stanice ČHMÚ", 11.5f);
            AppendText(rtb,
                "• 19 parametrů včetně Přehledu 6 parametrů najednou, Výškové analýzy Evropy (850 / 700 / 500 hPa), Synoptické analýzy a Synoptické předpovědi Evropy (ČHMÚ, DWD, UK Met Office, KNMI, Met Éireann + 6 živých textových synoptických rozborů), Slunečního svitu (%), Zimních a silničních jevů (0–5), UTCI Min/Max (°C), CAPE (J/kg), Výšky nulové izotermy (m n. m.) a Rosného bodu 2m (°C).\n" +
                "• Nulová izoterma (1000–500 hPa | Tw 0 °C | CCL) a více-modelový Termodiagram (Skew-T / Emagram): Po kliknutí do mapy lze v okně meteogramu přepnout na 2D profil nulové izotermy (T = 0 °C, izobarická vlhká teplota Tw = 0 °C, CCL) nebo otevřít Termodiagram s reálnými geopotenciálními výškami (m n. m.), horizontem až 10 dní a barevným porovnáním až 8 modelů v jednom grafu.\n" +
                "• Detailní podrobování map ČR při přiblížení: Při zvětšení v záložkách Výběr oblast, Detail mapy nebo Přehled 6 parametrů se automaticky vektorově dokreslují okresní města (59 měst od 1,35×), ostré hranice ORP (od 1,6×) a dalších 134 měst ORP (od 2,25×).\n" +
                "• Ansámblový meteogram a porovnání modelů: Horní lišta „Porovnání“ umožňuje jedním kliknutím přepnout tabulky i mapy na „Δ Odchylku od ref. modelu“ nebo „Δ Změnu oproti min. běhu“ (Run-to-Run trend). Meteogram vykresluje pásmo P10–P90, medián, spaghetti křivky a interaktivní odečet pod kurzorem.\n" +
                "• Aktuální měření stanic ČHMÚ (OpenData): Přepínač „Stanice ČHMÚ (OpenData)“ zobrazí v mapách i v meteogramu reálná 10minutová měření stanic ČHMÚ s časem měření (k HH:mm) a možností automatické aktualizace každých 10 minut („Auto 10 min“). Kliknutím na stanici v mapě se otevře detail s aktuální hodnotou, naměřeným minimem i maximem a grafem vývoje. V tabulce Krajů (i v CSV exportu) se navíc automaticky spočítají verifikační řádky Bias (Model − Měření) a MAE (průměrná absolutní chyba) se zvýrazněním nejpřesnějšího modelu (★).\n" +
                "• Časová osa: Šipky ← / → posouvají časové kroky, Mezerník spouští animaci (0.5×, 1×, 2×) s plynulým předvýpočtem snímků.\n\n");

            AppendHeading(rtb, "4. Okno ⚙ Nastavení, sezónní vzhled, šifrování klíčů a diagnostika", 11.5f);
            AppendText(rtb,
                "• Tlačítko „⚙ Nastavení“ v horní liště sdružuje výběr zdroje dat, API klíče, nastavení vzhledu, výstupní složku, automatické stahování a správu mezipaměti.\n" +
                "• Sezónní vzhled aplikace (Jaro / Léto / Podzim / Zima): Horní banner i barevné ladění okna se automaticky přizpůsobují aktuálnímu ročnímu období. V okně ⚙ Nastavení lze automatickou změnu kdykoli vypnout a zvolit klasický výchozí tmavý vzhled (nebo pevný roční motiv).\n" +
                "• Návrh na změnu: Tlačítko v horní liště otevírá formulář pro napsání návrhu či chyby s odesláním přes Gmail v prohlížeči, Outlook Web nebo zkopírováním textu e-mailu na adresu tom.kvapil89@gmail.com (funguje i na pracovních PC bez nastaveného mailto).\n" +
                "• Zabezpečení DPAPI: API klíče (Meteologix i Open-Meteo) se do settings.json ukládají šifrovaně pomocí vestavěné ochrany Windows DPAPI.\n" +
                "• Offline záloha a Diagnostika: Při výpadku sítě aplikace automaticky načte poslední dostupná data z mezipaměti (až 72 h) s označením OFFLINE ZÁLOHA. Tlačítko Diagnostika vypíše provozní přehled a otevře složku rotovaných logů.");
        }

        private static void AppendHeading(RichTextBox rtb, string text, float size)
        {
            rtb.SelectionFont = new Font("Segoe UI", size, FontStyle.Bold);
            rtb.SelectionColor = Color.FromArgb(15, 23, 42);
            rtb.AppendText(text + "\n");
        }

        private static void AppendText(RichTextBox rtb, string text)
        {
            rtb.SelectionFont = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            rtb.SelectionColor = Color.FromArgb(51, 65, 85);
            rtb.AppendText(text);
        }
    }
}
