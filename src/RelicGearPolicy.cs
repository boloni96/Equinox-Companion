namespace EquinoxCompanion;

// Item rows, never translated names or models. Some early stages are white
// or blue. Include the shield at the end of each PLD weapon block.
// Cross-checked against RelicItem and AnimaWeaponItem in xivapi/ffxiv-datamining,
// the weapons, armor and tools indexes in fae-industries/ffxiv-collect
// (a7828c85f819d28894fd9d047f889d8bae4d10f6) and Teamcraft's equipment rows.
// Recheck non-purple stages when a new relic series is released.
internal static class RelicGearPolicy
{
    internal static string? Series(uint raw)=>(raw%1_000_000) switch
    {
        1665 or 1735 or 1805 or 1874 or 1944 or 2046 or 2135 or 2191 or 2192 or 7887 or
        1675 or 1746 or 1816 or 1885 or 1955 or 2052 or 2140 or 2213 or 2214 or 2306 or 7888 or
        >=6257 and <=6266 or >=7824 and <=7843 or >=7863 and <=7872 or >=8649 and <=8658 or
        >=9250 and <=9254 or >=9491 and <=9501 or >=10054 and <=10064 => "Zodiac",

        >=13223 and <=13236 or >=13597 and <=13624 or >=14870 and <=14883 or
        >=15223 and <=15264 or >=16050 and <=16063 => "Anima",

        >=17742 and <=17832 or >=21942 and <=22305 or >=22925 and <=22972 or
        >=24039 and <=24121 or >=24643 and <=24792 => "Eureka",

        >=30228 and <=30245 or >=30767 and <=30802 or >=32651 and <=32686 or
        >=33462 and <=33479 => "Resistance",
        >=30142 and <=30226 or >=30715 and <=30749 or >=31358 and <=31392 or
        >=32723 and <=32792 or >=33613 and <=33647 => "Bozja armor",

        >=38400 and <=38419 or >=39144 and <=39163 or >=39920 and <=39939 or
        >=40932 and <=40951 => "Manderville",

        >=47006 and <=47027 or >=47869 and <=47890 or >=50032 and <=50053 or
        >=50978 and <=51021 => "Phantom",
        >=47758 and <=47862 or >=51811 and <=51950 => "Occult Crescent armor",

        2327 or 2354 or 2379 or 2404 or 2429 or 2455 or 2480 or 2506 or 2532 or 2558 or 2584 or
        >=8436 and <=8446 or >=10132 and <=10142 => "Lucis tools",
        >=29612 and <=29644 or >=30282 and <=30303 or >=31714 and <=31724 => "Skysteel tools",
        >=33154 and <=33161 or >=33356 and <=33358 => "Resplendent tools",
        >=38715 and <=38747 or >=39732 and <=39753 or >=41180 and <=41201 => "Splendorous tools",
        >=45679 and <=45689 or >=49053 and <=49063 or >=49148 and <=49158 or
        >=51778 and <=51788 => "Cosmic tools",
        _=>null
    };

    // Purple equipment is a conservative fallback for new stages, replicas
    // and special pieces such as the Eternity Ring. Never flag materials by color.
    internal static bool Protected(uint item,uint rarity,bool equipment)=>
        Series(item)!=null || equipment && rarity==4;
}
