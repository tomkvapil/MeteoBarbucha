namespace MeteoBarbucha.Core.Geo
{
    /// <summary>
    /// Simplified cartographic polylines (lon, lat pairs in WGS84) of major Czech rivers
    /// for the unified clean ČHMÚ-style vector basemap.
    /// </summary>
    public static class CzechRiversGeoData
    {
        public static readonly float[][] MajorRivers = new float[][]
        {
            // Labe (Krkonoše -> Hradec Králové -> Pardubice -> Kolín -> Mělník -> Ústí n. L. -> Děčín -> Hřensko)
            new float[]
            {
                15.54f, 50.77f, 15.61f, 50.62f, 15.65f, 50.52f, 15.81f, 50.43f, 15.85f, 50.32f,
                15.83f, 50.21f, 15.78f, 50.04f, 15.56f, 50.03f, 15.32f, 50.04f, 15.20f, 50.03f,
                15.12f, 50.14f, 14.95f, 50.18f, 14.70f, 50.18f, 14.52f, 50.26f, 14.47f, 50.35f,
                14.37f, 50.42f, 14.25f, 50.43f, 14.13f, 50.53f, 14.04f, 50.66f, 14.21f, 50.78f,
                14.23f, 50.88f
            },
            // Vltava (Šumava -> Lipno -> Český Krumlov -> České Budějovice -> Orlík -> Praha -> Mělník)
            new float[]
            {
                13.59f, 48.98f, 13.79f, 48.88f, 14.00f, 48.77f, 14.15f, 48.66f, 14.26f, 48.63f,
                14.32f, 48.81f, 14.47f, 48.97f, 14.44f, 49.15f, 14.38f, 49.26f, 14.19f, 49.41f,
                14.18f, 49.55f, 14.35f, 49.73f, 14.43f, 49.87f, 14.40f, 49.99f, 14.42f, 50.09f,
                14.39f, 50.20f, 14.34f, 50.27f, 14.47f, 50.35f
            },
            // Ohře (Cheb -> Sokolov -> Karlovy Vary -> Kadaň -> Žatec -> Louny -> Litoměřice)
            new float[]
            {
                12.23f, 50.09f, 12.37f, 50.08f, 12.64f, 50.18f, 12.87f, 50.23f, 13.08f, 50.33f,
                13.27f, 50.38f, 13.54f, 50.33f, 13.80f, 50.36f, 14.01f, 50.40f, 14.13f, 50.53f
            },
            // Berounka (Plzeň -> Křivoklát -> Beroun -> Praha-Lahovice)
            new float[]
            {
                13.38f, 49.75f, 13.55f, 49.88f, 13.72f, 49.97f, 13.90f, 50.02f, 14.07f, 49.96f,
                14.23f, 49.94f, 14.40f, 49.99f
            },
            // Sázava (Žďár -> Havlíčkův Brod -> Světlá -> Zruč -> Sázava -> Davle)
            new float[]
            {
                15.94f, 49.57f, 15.58f, 49.61f, 15.40f, 49.67f, 15.10f, 49.74f, 14.90f, 49.87f,
                14.68f, 49.88f, 14.40f, 49.89f
            },
            // Lužnice (Novohradské hory -> Třeboň -> Veselí -> Tábor -> Bechyně -> Týn n. Vlt.)
            new float[]
            {
                14.91f, 48.80f, 14.79f, 49.00f, 14.70f, 49.18f, 14.66f, 49.41f, 14.47f, 49.30f,
                14.39f, 49.23f
            },
            // Otava (Sušice -> Strakonice -> Písek -> Zvíkov)
            new float[]
            {
                13.52f, 49.23f, 13.73f, 49.29f, 13.90f, 49.26f, 14.15f, 49.31f, 14.19f, 49.44f
            },
            // Jizera (Jizerské hory -> Semily -> Turnov -> Mladá Boleslav -> Brandýs)
            new float[]
            {
                15.38f, 50.81f, 15.33f, 50.60f, 15.15f, 50.59f, 14.98f, 50.52f, 14.90f, 50.41f,
                14.81f, 50.28f, 14.71f, 50.18f
            },
            // Orlice (Žamberk -> Týniště -> Hradec Králové)
            new float[]
            {
                16.46f, 50.09f, 16.24f, 50.12f, 16.08f, 50.15f, 15.83f, 50.21f
            },
            // Morava (Králický Sněžník -> Hanušovice -> Mohelnice -> Olomouc -> Kroměříž -> Uherské Hradiště -> Hodonín -> Lanžhot)
            new float[]
            {
                16.85f, 50.20f, 16.93f, 50.07f, 16.92f, 49.94f, 16.92f, 49.78f, 17.07f, 49.70f,
                17.25f, 49.59f, 17.34f, 49.44f, 17.39f, 49.30f, 17.50f, 49.18f, 17.46f, 49.07f,
                17.32f, 48.95f, 17.13f, 48.85f, 16.95f, 48.62f
            },
            // Dyje (Dačice -> Vranov -> Znojmo -> Nové Mlýny -> Břeclav -> soutok s Moravou)
            new float[]
            {
                15.43f, 49.08f, 15.56f, 48.92f, 15.81f, 48.90f, 16.05f, 48.85f, 16.38f, 48.82f,
                16.65f, 48.88f, 16.88f, 48.76f, 16.95f, 48.62f
            },
            // Svratka (Žďárské vrchy -> Tišnov -> Brno -> Nové Mlýny)
            new float[]
            {
                16.06f, 49.66f, 16.30f, 49.53f, 16.42f, 49.35f, 16.61f, 49.19f, 16.62f, 49.02f,
                16.65f, 48.89f
            },
            // Jihlava (Jihlava -> Třebíč -> Ivančice -> Nové Mlýny)
            new float[]
            {
                15.59f, 49.40f, 15.88f, 49.22f, 16.20f, 49.12f, 16.38f, 49.10f, 16.62f, 48.91f
            },
            // Bečva (Vsetín -> Valašské Meziříčí -> Hranice -> Přerov -> Tovačov)
            new float[]
            {
                18.00f, 49.34f, 17.97f, 49.47f, 17.73f, 49.55f, 17.45f, 49.46f, 17.32f, 49.41f
            },
            // Odra (Oderské vrchy -> Odry -> Studénka -> Ostrava -> Bohumín)
            new float[]
            {
                17.52f, 49.61f, 17.83f, 49.66f, 18.07f, 49.72f, 18.26f, 49.82f, 18.35f, 49.91f
            },
            // Opava (Krnov -> Opava -> Ostrava)
            new float[]
            {
                17.70f, 50.09f, 17.90f, 49.94f, 18.14f, 49.89f, 18.25f, 49.84f
            }
        };
    }
}
