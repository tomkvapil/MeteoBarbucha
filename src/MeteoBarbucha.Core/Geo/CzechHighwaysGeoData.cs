namespace MeteoBarbucha.Core.Geo
{
    /// <summary>
    /// Major Czech Republic motorway network (D0–D56) in WGS-84 (lon, lat) pairs
    /// for crisp vector highway overlays in CzechMaps and ShiftOverview.
    /// </summary>
    public static class CzechHighwaysGeoData
    {
        public static readonly float[][] Motorways =
        {
            // D0 Pražský okruh (J/Z/V části)
            new float[] { 14.27f,50.10f, 14.30f,50.03f, 14.37f,49.98f, 14.48f,49.98f, 14.59f,50.00f, 14.64f,50.06f, 14.61f,50.12f },
            // D1 Praha – Mirošovice – Humpolec – Jihlava – Velké Meziříčí – Brno – Vyškov – Kroměříž – Přerov – Lipník – Ostrava – Bohumín (PL)
            new float[]
            {
                14.49f,50.04f, 14.58f,49.99f, 14.72f,49.92f, 14.92f,49.82f, 15.14f,49.68f,
                15.36f,49.55f, 15.59f,49.43f, 15.80f,49.40f, 16.01f,49.36f, 16.24f,49.28f,
                16.43f,49.22f, 16.61f,49.17f, 16.82f,49.20f, 17.00f,49.28f, 17.24f,49.30f,
                17.40f,49.33f, 17.45f,49.44f, 17.59f,49.53f, 17.74f,49.56f, 17.95f,49.65f,
                18.14f,49.76f, 18.26f,49.85f, 18.36f,49.91f, 18.43f,49.94f
            },
            // D2 Brno – Hustopeče – Břeclav – Lanžhot (SK)
            new float[] { 16.61f,49.17f, 16.67f,49.06f, 16.74f,48.94f, 16.88f,48.77f, 16.96f,48.69f },
            // D3 Mezno – Tábor – Soběslav – Veselí n. L. – České Budějovice – Kaplice (AT)
            new float[] { 14.67f,49.54f, 14.68f,49.42f, 14.71f,49.26f, 14.70f,49.18f, 14.55f,49.05f, 14.51f,48.96f, 14.48f,48.76f },
            // D4 Praha – Dobříš – Příbram – Písek
            new float[] { 14.39f,49.98f, 14.27f,49.87f, 14.17f,49.78f, 14.07f,49.65f, 14.07f,49.48f, 14.14f,49.34f },
            // D5 Praha – Beroun – Rokycany – Plzeň – Stříbro – Rozvadov (DE)
            new float[]
            {
                14.29f,50.05f, 14.07f,49.96f, 13.84f,49.84f, 13.60f,49.75f,
                13.38f,49.70f, 13.14f,49.71f, 12.88f,49.68f, 12.66f,49.66f, 12.53f,49.65f
            },
            // D6 Praha – Slaný/Nové Strašecí – Lubenec – Karlovy Vary – Sokolov – Cheb (DE)
            new float[]
            {
                14.28f,50.09f, 14.01f,50.13f, 13.73f,50.15f, 13.45f,50.14f,
                13.18f,50.15f, 12.87f,50.23f, 12.64f,50.18f, 12.37f,50.08f, 12.23f,50.08f
            },
            // D7 Praha – Slaný – Louny – Chomutov
            new float[] { 14.29f,50.11f, 14.12f,50.21f, 13.94f,50.30f, 13.79f,50.36f, 13.57f,50.41f, 13.42f,50.46f },
            // D8 Praha – Roudnice n. L. – Lovosice – Ústí n. L. – Petrovice (DE)
            new float[] { 14.46f,50.14f, 14.37f,50.28f, 14.24f,50.41f, 14.05f,50.52f, 14.00f,50.67f, 13.97f,50.79f },
            // D10 Praha – Stará Boleslav – Mladá Boleslav – Turnov
            new float[] { 14.60f,50.11f, 14.70f,50.20f, 14.87f,50.35f, 14.94f,50.43f, 15.05f,50.53f, 15.15f,50.59f },
            // D11 Praha – Poděbrady – Chlumec n. C. – Hradec Králové – Jaroměř – Trutnov
            new float[] { 14.61f,50.11f, 14.88f,50.13f, 15.14f,50.15f, 15.46f,50.15f, 15.79f,50.21f, 15.89f,50.34f },
            // D35 Turnov/Liberec – Hradec Králové – Vysoké Mýto – Mohelnice – Olomouc – Lipník n. B.
            new float[] { 15.15f,50.59f, 15.06f,50.76f },
            new float[] { 15.79f,50.21f, 15.84f,50.10f, 16.05f,49.99f, 16.25f,49.93f },
            new float[] { 16.92f,49.77f, 17.08f,49.70f, 17.25f,49.59f, 17.46f,49.56f, 17.59f,49.53f },
            // D46 Vyškov – Prostějov – Olomouc
            new float[] { 17.00f,49.28f, 17.10f,49.47f, 17.25f,49.59f },
            // D48 Bělotín – Nový Jičín – Příbor – Frýdek-Místek – Český Těšín (PL)
            new float[] { 17.81f,49.59f, 18.01f,49.60f, 18.17f,49.64f, 18.35f,49.68f, 18.59f,49.75f },
            // D52 Brno – Rajhrad – Pohořelice – Mikulov
            new float[] { 16.60f,49.17f, 16.58f,49.06f, 16.52f,48.98f, 16.62f,48.81f },
            // D55 Hulín – Otrokovice – Staré Město – Bzenec
            new float[] { 17.45f,49.33f, 17.52f,49.21f, 17.44f,49.07f, 17.29f,48.97f },
            // D56 Ostrava – Frýdek-Místek
            new float[] { 18.27f,49.81f, 18.31f,49.74f, 18.35f,49.68f }
        };
    }
}
