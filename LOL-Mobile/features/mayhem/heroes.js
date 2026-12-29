// 英雄编号取自桌面 cslol-champion-search.json，Jade_ 皮肤别名共用同一英雄。
// 本地路线只提供玩法参考。每条前三件为核心顺序，其余为后续替换选项，商店价格由 catalog 提供。
function route(title, first, second, third, ...optional) {
  return { local: true, title, core: [first, second, third], optional }
}

// 法术输出、消耗与近战法师
const burst = route('法穿爆发', 6655, 4645, 3089, 3135, 3157, 4646)
const poke = route('远程消耗', 4628, 6655, 4645, 3089, 3135, 3102)
const artillery = route('远程灼烧', 2503, 6653, 4628, 3137, 3089, 3165)
const blaze = route('持续灼烧', 6653, 3116, 2503, 8010, 3157, 3089)
const ult = route('大招爆发', 3118, 4646, 4645, 3089, 3157, 3135)
const ultBurn = route('大招灼烧', 3118, 6653, 3157, 3135, 3089, 3165)
const mana = route('法力成长', 6657, 3003, 3089, 3135, 3157, 4629)
const sustain = route('法力续航', 3003, 6653, 3116, 3089, 3135, 3157)
const control = route('技能循环', 3003, 4629, 3137, 3157, 3089, 3165)
const rush = route('突进爆发', 3152, 4646, 4645, 3157, 3089, 3135)
const dive = route('进场凝滞', 3157, 4645, 3089, 3135, 3152, 3102)
const lich = route('巫妖爆发', 3100, 4646, 3089, 4645, 3135, 3157)
const hybrid = route('法强特效', 2510, 3115, 3089, 3135, 3157, 4645)
const apDuel = route('法系持续普攻', 3115, 4633, 3089, 3157, 3135, 3116)
const drain = route('近身吸血', 4633, 6653, 4629, 3157, 3089, 3065)
const slow = route('近战灼烧', 3116, 4633, 6653, 3157, 3065, 8010)
const gunblade = route('枪刃收割', 3146, 4645, 3157, 3089, 3135, 3100)
const ambush = route('隐身秒杀', 4646, 4645, 3089, 3100, 3135, 3102)

// 射手、远程物理技能与刺客
const rapid = route('攻速暴击', 3032, 3031, 3046, 3036, 3072, 6673)
const splash = route('分裂暴击', 3032, 3085, 3031, 3036, 3072, 6673)
const execute = route('暴击收割', 6676, 3031, 3036, 3072, 3094, 6673)
const sniper = route('火炮狙击', 3095, 3094, 3031, 3036, 6676, 3072)
const spellCrit = route('夺萃暴击', 3508, 3031, 6675, 3036, 3072, 6673)
const critDuel = route('近战暴击', 3046, 3031, 6673, 3072, 3036, 6333)
const hit = route('攻速特效', 3153, 3124, 3302, 3091, 6672, 3072)
const multi = route('分裂特效', 3124, 3085, 3153, 3302, 3091, 6672)
const magicHit = route('混伤特效', 3115, 3124, 3089, 3302, 3157, 3091)
const manaBow = route('魔宗消耗', 3004, 3142, 6694, 3814, 6695, 6696)
const spellBow = route('三相魔宗', 3078, 3004, 3161, 6694, 3072, 3156)
const artilleryAD = route('穿甲大招', 3142, 6696, 6694, 6676, 3814, 6695)
const assassin = route('穿甲收割', 126697, 3142, 3814, 6694, 6695, 6696)
const lethal = route('穿甲爆发', 6698, 6692, 6694, 3814, 6695, 3142)
const ambushAD = route('突袭脱身', 4004, 3142, 6694, 3814, 6695, 126697)

// 战士、坦克和保护
const bruiser = route('焚天续战', 6610, 3071, 3053, 6333, 3065, 3161)
const skirmish = route('星蚀换血', 6692, 6610, 6333, 3071, 3156, 3161)
const cleave = route('黑切追击', 3071, 6631, 3053, 6333, 3742, 2501)
const shred = route('破败强攻', 3153, 3071, 6333, 3091, 3053, 6610)
const lifesap = route('贪欲续航', 3074, 6610, 6333, 3071, 3156, 3161)
const trinity = route('三相战士', 3078, 6610, 3053, 6333, 3071, 3065)
const duelist = route('咒刃单挑', 3074, 3078, 6333, 3156, 3071, 3161)
const pursuit = route('挺进追击', 6631, 3078, 3053, 3742, 6333, 4401)
const speed = route('移速冲阵', 3078, 3742, 4401, 3053, 6333, 3071)
const juggernaut = route('重装强攻', 3748, 2501, 3053, 3071, 3065, 3143)
const titan = route('生命普攻', 3084, 3748, 2501, 3065, 3075, 6665)
const giant = route('生命成长', 3084, 3083, 6665, 3068, 3065, 3075)
const wall = route('双抗承伤', 6665, 3075, 2504, 3143, 3083, 2502)
const fire = route('贴身献祭', 3068, 6665, 2502, 3065, 3075, 3083)
const regen = route('近身回血', 2502, 3065, 3083, 6665, 3143, 3075)
const frost = route('冰拳黏人', 6662, 3119, 3065, 2502, 6665, 3075)
const armor = route('反伤抗普攻', 3075, 3110, 6665, 3143, 2504, 3083)
const engage = route('先手控场', 3119, 2502, 6665, 8020, 3075, 3065)
const protector = route('保护后排', 3190, 3109, 3050, 2504, 3075, 3107)
const initiate = route('开团支援', 3050, 3190, 3742, 3109, 3143, 2504)
const moon = route('群体治疗', 6617, 3107, 6621, 3504, 6616, 3222)
const ward = route('护盾增益', 3504, 6617, 6616, 3107, 6621, 3222)
const echo = route('攻守回响', 6620, 6617, 3504, 6616, 6621, 3107)
const tempo = route('移速增益', 2065, 4005, 3107, 6616, 3190, 3222)
const supportHit = route('普攻治疗', 124011, 3504, 6617, 6621, 3107, 6616)

// 按默认形态标记射程；heal / shield 指能对队友生效，immobilize 包含缚地。
// stealth 包含伪装和隐形。离开潜行可触发暗影疾奔，不代表英雄具有位移技能。
// https://wiki.leagueoflegends.com/en-us/Stealth
// 每行分别为英雄特征、机制相关强化的参考顺序和可切换路线。局内实际持有物及个性化偏好会参与重排。
function hero(traits, favorites, ...routes) {
  return { traits: traits.split(' '), favorites, routes }
}

const roster = {
  1: hero('ranged mana immobilize shield pet', [1104, 1088, 1323, 1048, 1390], ult, burst), // Annie
  2: hero('melee mana attack', [3131, 1079, 1138, 3134, 1305], pursuit, lifesap), // Olaf
  3: hero('melee mana dash immobilize shield', [1018, 1327, 1323, 3264, 1413], engage, rush, wall), // Galio
  4: hero('ranged mana immobilize attack', [1058, 1115, 1996, 1323, 1054], lich, rapid, control), // TwistedFate
  5: hero('melee mana attack dash immobilize', [1079, 1058, 2143, 3131, 1019], bruiser, shred), // XinZhao
  6: hero('ranged mana attack dash immobilize', [1181, 1041, 3134, 2102, 1001], cleave, titan), // Urgot
  7: hero('ranged mana dash immobilize stealth', [1019, 1027, 1048, 1030, 1073], burst, lich), // Leblanc
  8: hero('ranged', [1332, 1015, 1041, 1030, 3094], drain, rush), // Vladimir
  9: hero('ranged mana dash immobilize', [1112, 1194, 2131, 1088, 1045], ultBurn, dive), // FiddleSticks
  10: hero('melee mana attack heal transform', [1129, 1225, 1081, 1079, 2009], apDuel, magicHit, rapid), // Kayle
  11: hero('melee mana attack dash', [1225, 1058, 1079, 1138, 1326], hit, critDuel), // MasterYi
  12: hero('melee mana dash immobilize heal', [1018, 1375, 1323, 1095, 1413], engage, protector), // Alistar
  13: hero('ranged mana immobilize', [1311, 3051, 3036, 1030, 1056], mana, control), // Ryze
  14: hero('melee mana immobilize dash stack', [1204, 1152, 1041, 2102, 1181], giant, titan, lethal), // Sion
  15: hero('ranged mana attack', [1328, 1356, 1081, 1058, 1047], rapid, spellCrit), // Sivir
  16: hero('ranged mana heal immobilize', [2108, 2004, 1141, 1037, 2104], moon, ward), // Soraka
  17: hero('ranged mana attack stealth', [1092, 1045, 2128, 1406, 1225], artillery, magicHit, ultBurn), // Teemo
  18: hero('ranged mana attack dash immobilize', [1328, 1081, 1115, 1058, 1322], rapid, execute), // Tristana
  19: hero('melee mana dash immobilize attack', [3131, 1015, 1079, 1181, 1112], shred, regen), // Warwick
  20: hero('melee mana dash immobilize', [1018, 2131, 1112, 1041, 1323], fire, rush), // Nunu
  21: hero('ranged mana attack', [1048, 3018, 1211, 2131, 1088], execute, artilleryAD), // MissFortune
  22: hero('ranged mana attack immobilize', [1081, 1225, 1044, 1058, 1115], rapid, splash, manaBow), // Ashe
  23: hero('melee dash attack spin', [3131, 1019, 1047, 1079, 1328], critDuel, duelist), // Tryndamere
  24: hero('melee mana attack dash immobilize', [1019, 1058, 1996, 1079, 1054], trinity, hybrid), // Jax
  25: hero('ranged mana immobilize shield', [1045, 1092, 1323, 1011, 1406], blaze, ultBurn, ward), // Morgana
  26: hero('ranged mana immobilize', [1068, 1088, 1323, 1044, 1098], control, tempo), // Zilean
  27: hero('melee mana immobilize', [1045, 1092, 1406, 1305, 2102], slow, wall), // Singed
  28: hero('melee mana dash immobilize stealth', [1019, 1084, 1048, 1326, 1038], lich, ambush), // Evelynn
  29: hero('ranged mana attack stealth', [1225, 1087, 1115, 1036, 1322], multi, splash, magicHit), // Twitch
  30: hero('ranged mana', [1088, 2118, 1045, 1194, 1092], artillery, ultBurn), // Karthus
  31: hero('melee mana immobilize stack', [1204, 1041, 1152, 1088, 2102], giant, burst), // Chogath
  32: hero('melee mana dash immobilize', [1018, 1088, 1323, 2102, 1413], fire, ultBurn), // Amumu
  33: hero('melee mana dash immobilize', [3265, 3049, 1018, 1327, 1041], armor, wall), // Rammus
  34: hero('ranged mana immobilize', [1311, 1045, 1092, 3051, 1323], mana, artillery, sustain), // Anivia
  35: hero('melee mana dash immobilize pet stealth', [1104, 1045, 2042, 1019, 1092], blaze, assassin), // Shaco
  36: hero('melee', [1152, 1041, 1064, 1181, 1015], giant, titan, regen), // DrMundo
  37: hero('ranged mana heal shield immobilize', [2004, 1118, 1076, 2104, 1030], moon, echo, lich), // Sona
  38: hero('melee mana dash', [1019, 1027, 1311, 3051, 1030], mana, lich), // Kassadin
  39: hero('melee mana attack dash immobilize', [1019, 1079, 1225, 1063, 1138], shred, hit, trinity), // Irelia
  40: hero('ranged mana heal shield immobilize', [1095, 1141, 3149, 3025, 2104], ward, tempo), // Janna
  41: hero('melee mana attack', [1048, 3018, 1996, 1336, 1084], spellCrit, artilleryAD), // Gangplank
  42: hero('ranged mana attack dash', [1996, 1048, 1084, 1054, 1113], spellBow, spellCrit), // Corki
  43: hero('ranged mana shield immobilize', [1118, 1076, 3149, 1133, 1030], poke, ward, echo), // Karma
  44: hero('melee mana attack heal shield immobilize', [1058, 1018, 1324, 2004, 1095], protector, frost), // Taric
  45: hero('ranged mana immobilize stack', [1204, 1030, 1390, 1048, 1180], burst, mana), // Veigar
  48: hero('melee mana attack immobilize', [1079, 1181, 3134, 1996, 1058], pursuit, duelist), // Trundle
  50: hero('ranged mana immobilize stack', [1204, 1045, 1015, 2102, 1041], ultBurn, slow, giant), // Swain
  51: hero('ranged mana attack dash immobilize', [1115, 3018, 3052, 1047, 1336], sniper, execute), // Caitlyn
  53: hero('melee mana immobilize', [1323, 1375, 1018, 1327, 1136], engage, burst, protector), // Blitzcrank
  54: hero('melee mana dash immobilize', [1088, 3265, 1194, 3049, 1018], armor, ult, rush), // Malphite
  55: hero('melee dash spin', [1214, 1019, 1027, 1112, 1225], gunblade, hybrid, hit), // Katarina
  56: hero('melee mana attack dash immobilize', [1088, 1413, 1344, 1079, 1011], artilleryAD, bruiser), // Nocturne
  57: hero('melee mana dash immobilize', [1018, 1323, 1375, 1088, 1045], engage, blaze), // Maokai
  58: hero('melee dash immobilize attack', [1019, 2143, 1063, 1344, 1079], bruiser, skirmish), // Renekton
  59: hero('melee mana dash immobilize', [1018, 1323, 1413, 1019, 1211], bruiser, initiate, lethal), // JarvanIV
  60: hero('ranged mana transform dash immobilize attack pet', [1104, 1054, 1048, 1019, 1097], ambush, hybrid), // Elise
  61: hero('ranged mana immobilize shield', [1088, 1194, 1048, 1030, 1390], burst, control), // Orianna
  62: hero('melee mana dash immobilize attack spin stealth', [1214, 1413, 1019, 2143, 1996], trinity, bruiser), // MonkeyKing
  63: hero('ranged mana immobilize', [1045, 1092, 2128, 1406, 1088], artillery, blaze), // Brand
  64: hero('melee dash immobilize shield', [1019, 1027, 1063, 1315, 2143], skirmish, lethal), // LeeSin
  67: hero('ranged mana attack dash immobilize stealth', [1225, 1019, 1081, 1115, 3016], hit, rapid), // Vayne
  68: hero('melee', [1045, 1092, 1194, 2128, 2102], slow, dive), // Rumble
  69: hero('ranged mana immobilize', [1311, 3051, 1045, 1098, 1092], sustain, mana), // Cassiopeia
  72: hero('melee mana dash immobilize', [1018, 1041, 1375, 2102, 1327], giant, engage), // Skarner
  74: hero('ranged mana pet immobilize', [1104, 1045, 1390, 1092, 1133], artillery, burst), // Heimerdinger
  75: hero('melee mana stack attack', [1204, 1996, 1181, 1041, 2102], trinity, frost, artillery), // Nasus
  76: hero('ranged mana transform dash heal', [1113, 1133, 2103, 1019, 1054], poke, lich, echo), // Nidalee
  77: hero('melee mana attack immobilize noUlt', [2102, 1045, 1018, 1181, 1079], fire, slow, trinity), // Udyr
  78: hero('melee mana dash immobilize', [1018, 1327, 2078, 1996, 1375], frost, bruiser), // Poppy
  79: hero('melee mana dash immobilize', [1019, 1323, 1018, 1048, 1027], rush, engage), // Gragas
  80: hero('melee mana dash immobilize', [2143, 1084, 1019, 1007, 1048], skirmish, lethal), // Pantheon
  81: hero('ranged mana attack dash', [1996, 1058, 1113, 1133, 1019], spellBow, manaBow, lich), // Ezreal
  82: hero('melee immobilize', [2102, 1045, 1015, 1041, 1092], slow, giant), // Mordekaiser
  83: hero('melee mana attack pet', [1104, 1996, 1079, 1181, 1007], trinity, lethal), // Yorick
  84: hero('melee dash stealth', [1019, 1027, 1048, 1326, 1315], gunblade, rush), // Akali
  85: hero('ranged immobilize', [1194, 1088, 1011, 1112, 1323], dive, rush), // Kennen
  86: hero('melee spin', [1214, 1047, 1064, 1041, 1305], pursuit, critDuel, juggernaut), // Garen
  89: hero('melee mana dash immobilize', [1018, 1375, 1323, 1327, 1149], engage, protector, fire), // Leona
  90: hero('ranged mana immobilize pet', [1104, 1045, 1092, 2128, 2131], artillery, blaze), // Malzahar
  91: hero('melee mana dash stealth', [1019, 1027, 1084, 1326, 1073], lethal, assassin), // Talon
  92: hero('melee dash attack immobilize', [1019, 1027, 1063, 1315, 2143], skirmish, lifesap), // Riven
  96: hero('ranged mana attack', [1225, 1115, 1087, 1081, 1036], multi, hit, artillery), // KogMaw
  98: hero('melee dash attack immobilize shield', [1018, 1181, 1041, 1152, 1095], titan, protector), // Shen
  99: hero('ranged mana immobilize shield', [1113, 1088, 1194, 1133, 1048], poke, burst, ward), // Lux
  101: hero('ranged mana immobilize', [1113, 1133, 2103, 1048, 1390], poke, artillery), // Xerath
  102: hero('melee dash attack immobilize transform stack', [1058, 1054, 1041, 1181, 1045], drain, hybrid, titan), // Shyvana
  103: hero('ranged mana dash immobilize', [1019, 1027, 1349, 1048, 1030], ult, burst), // Ahri
  104: hero('ranged mana attack dash', [1019, 3049, 3018, 1084, 1063], execute, skirmish), // Graves
  105: hero('melee mana dash immobilize', [1019, 1027, 1996, 1048, 1011], lich, dive), // Fizz
  106: hero('melee mana attack dash immobilize', [1181, 1058, 1996, 1018, 1079], frost, hybrid, trinity), // Volibear
  107: hero('melee dash attack immobilize stealth', [2042, 1019, 1027, 3018, 1326], assassin, critDuel), // Rengar
  110: hero('ranged mana attack immobilize', [1225, 1081, 1195, 1022, 1054], hit, manaBow, magicHit), // Varus
  111: hero('melee mana dash immobilize', [1018, 1375, 1327, 1323, 1149], engage, protector), // Nautilus
  112: hero('ranged mana immobilize', [1045, 1030, 1390, 1133, 1092], burst, artillery), // Viktor
  113: hero('melee mana dash immobilize', [1018, 1323, 1375, 1041, 2102], giant, fire), // Sejuani
  114: hero('melee mana dash attack immobilize heal', [1019, 1315, 1079, 1996, 1063], duelist, skirmish), // Fiora
  115: hero('ranged mana dash immobilize', [1113, 1133, 2103, 1045, 1088], artillery, poke), // Ziggs
  117: hero('ranged mana shield immobilize', [3149, 1076, 2004, 3025, 2133], ward, supportHit, echo), // Lulu
  119: hero('ranged mana attack immobilize', [3018, 1047, 1077, 1115, 1328], execute, sniper), // Draven
  120: hero('melee mana dash immobilize spin', [1214, 1026, 1305, 1098, 1413], speed, bruiser), // Hecarim
  121: hero('melee mana dash stealth', [1019, 1027, 1326, 2042, 1084], lethal, ambushAD), // Khazix
  122: hero('melee mana immobilize attack spin', [1214, 1041, 1305, 1079, 1138], cleave, trinity), // Darius
  126: hero('ranged mana transform dash immobilize', [1113, 1133, 2103, 1019, 1084], manaBow, skirmish), // Jayce
  127: hero('ranged mana dash immobilize', [1088, 1323, 1019, 1048, 1018], ult, dive), // Lissandra
  131: hero('melee mana dash immobilize attack', [1413, 1011, 1088, 1019, 1054], rush, apDuel), // Diana
  133: hero('ranged mana attack dash immobilize', [1115, 1322, 1081, 3018, 1019], sniper, assassin), // Quinn
  134: hero('ranged mana immobilize', [1048, 1088, 1030, 1133, 1390], burst, poke), // Syndra
  136: hero('ranged mana immobilize stack', [1204, 1045, 1092, 2128, 1133], sustain, blaze), // AurelionSol
  141: hero('melee mana dash immobilize spin', [1019, 1027, 1138, 2143, 1214], bruiser, lethal), // Kayn
  142: hero('ranged mana dash immobilize', [1113, 1133, 1048, 2103, 1019], poke, lich), // Zoe
  143: hero('ranged mana immobilize pet', [1104, 1045, 1092, 1406, 1323], artillery, blaze), // Zyra
  145: hero('ranged mana attack dash stealth', [1225, 1054, 1113, 1129, 1081], magicHit, hit, poke), // Kaisa
  147: hero('ranged mana heal shield immobilize', [2004, 2104, 1088, 1133, 1095], control, moon, artillery), // Seraphine
  150: hero('ranged transform dash attack immobilize', [1081, 1115, 1018, 1323, 1079], cleave, titan), // Gnar
  154: hero('melee dash immobilize', [1018, 1015, 1375, 1041, 3262], regen, slow, giant), // Zac
  157: hero('melee dash immobilize attack', [1019, 1027, 1047, 1328, 1063], critDuel, shred), // Yasuo
  161: hero('ranged mana immobilize', [1113, 1133, 2131, 1045, 2103], artillery, poke), // Velkoz
  163: hero('ranged mana dash immobilize', [1133, 1323, 1045, 1390, 1030], control, artillery), // Taliyah
  164: hero('melee mana dash immobilize attack', [1996, 1019, 1027, 2143, 1058], duelist, trinity), // Camille
  166: hero('ranged mana attack dash stealth', [2010, 1225, 1081, 1019, 1326], rapid, hit), // Akshan
  200: hero('melee attack dash immobilize stack', [1225, 1019, 1079, 1063, 3016], hit, shred, bruiser), // Belveth
  201: hero('melee mana dash immobilize attack', [1018, 1327, 1375, 1323, 1079], protector, engage), // Braum
  202: hero('ranged mana attack immobilize', [3018, 1115, 1336, 3052, 1077], sniper, execute), // Jhin
  203: hero('ranged mana dash attack stack', [1204, 1019, 1081, 1115, 1328], rapid, hit), // Kindred
  221: hero('ranged mana dash attack', [1081, 1026, 1305, 1322, 1079], splash, rapid, spellCrit), // Zeri
  222: hero('ranged mana attack immobilize', [1115, 1328, 1322, 1081, 1356], splash, rapid, execute), // Jinx
  223: hero('melee mana dash immobilize attack shield', [1181, 1152, 1041, 1375, 1018], giant, titan, regen), // TahmKench
  233: hero('melee attack dash immobilize', [1079, 3131, 1138, 2143, 3263], bruiser, shred), // Briar
  234: hero('melee attack dash immobilize stealth', [1079, 1225, 2143, 1326, 1077], shred, execute), // Viego
  235: hero('ranged mana attack heal shield immobilize stack stealth', [1204, 1115, 3052, 1087, 2133], sniper, supportHit, execute), // Senna
  236: hero('ranged mana attack dash', [1058, 1019, 2010, 1996, 1047], spellCrit, execute), // Lucian
  238: hero('melee dash', [1019, 1027, 1084, 1211, 1349], lethal, assassin), // Zed
  240: hero('melee dash immobilize attack', [1019, 1181, 1041, 1079, 3134], cleave, juggernaut), // Kled
  245: hero('melee mana dash immobilize attack', [1019, 1027, 1996, 1048, 1326], lich, rush), // Ekko
  246: hero('melee mana dash immobilize stealth', [1019, 1027, 1088, 1194, 1084], lethal, artilleryAD), // Qiyana
  254: hero('melee mana dash immobilize attack', [1018, 1323, 1019, 2143, 1079], bruiser, skirmish), // Vi
  266: hero('melee dash immobilize', [2143, 1138, 1019, 1015, 1344], skirmish, bruiser), // Aatrox
  267: hero('ranged mana heal immobilize', [1076, 2004, 3149, 2108, 3163], echo, moon), // Nami
  268: hero('ranged mana attack dash immobilize pet', [1129, 1022, 1115, 1030, 1390], apDuel, magicHit, burst), // Azir
  350: hero('ranged mana heal shield dash', [2004, 2108, 1095, 1076, 1141], moon, ward), // Yuumi
  360: hero('ranged mana attack dash spin', [1112, 1077, 3018, 1047, 1214], execute, critDuel), // Samira
  412: hero('ranged mana dash immobilize shield stack', [1204, 1323, 1018, 1375, 1327], engage, protector), // Thresh
  420: hero('melee mana dash attack pet', [2143, 1138, 1344, 1413, 3134], bruiser, juggernaut), // Illaoi
  421: hero('melee dash immobilize attack', [1019, 1027, 2143, 1018, 1063], bruiser, lethal), // RekSai
  427: hero('ranged mana dash immobilize pet shield', [1104, 3149, 1095, 2104, 2042], ward, echo), // Ivern
  429: hero('ranged mana attack dash immobilize', [1225, 1081, 1079, 1115, 1058], hit, multi), // Kalista
  432: hero('ranged mana attack immobilize heal stack', [1204, 1054, 1129, 1076, 1087], lich, supportHit, protector), // Bard
  497: hero('melee mana dash heal shield immobilize', [1019, 1018, 1076, 3149, 1323], initiate, moon), // Rakan
  498: hero('ranged mana attack immobilize', [1328, 1087, 1047, 1115, 1058], spellCrit, rapid), // Xayah
  516: hero('melee mana dash immobilize', [1018, 1041, 1375, 1327, 2102], fire, giant), // Ornn
  517: hero('melee mana dash immobilize attack', [1019, 1027, 1015, 1138, 1030], rush, drain, ult), // Sylas
  518: hero('ranged mana immobilize stealth', [1088, 1011, 1323, 1048, 1194], rush, burst, hybrid), // Neeko
  523: hero('ranged mana attack immobilize', [3018, 2010, 1336, 1115, 1356], execute, splash), // Aphelios
  526: hero('melee mana dash immobilize', [1018, 1323, 1375, 1413, 1327], engage, initiate), // Rell
  555: hero('melee mana dash immobilize stealth', [1019, 1084, 1326, 3118, 1073], assassin, ambushAD), // Pyke
  711: hero('ranged mana dash immobilize', [1088, 1194, 1048, 1323, 1011], ult, burst), // Vex
  777: hero('melee dash immobilize attack', [1019, 1027, 1047, 1077, 1079], critDuel, shred), // Yone
  799: hero('melee dash immobilize attack', [1019, 1027, 1063, 1315, 2143], skirmish, bruiser), // Ambessa
  800: hero('ranged mana immobilize', [1048, 1133, 1390, 1030, 1045], burst, artillery), // Mel
  804: hero('ranged mana attack dash', [2010, 1328, 1225, 1081, 1115], rapid, multi), // Yunara
  805: hero('melee mana dash attack stack', [1129, 1225, 1019, 1027, 1054], hybrid, lich, gunblade), // Locke
  875: hero('melee attack immobilize dash', [1041, 1152, 1181, 3134, 1064], juggernaut, titan), // Sett
  876: hero('melee mana immobilize spin', [1045, 1092, 1026, 1406, 1214], drain, blaze), // Lillia
  887: hero('melee mana attack dash', [1129, 1079, 1019, 1225, 1138], apDuel, hybrid), // Gwen
  888: hero('ranged mana shield immobilize', [2004, 1088, 1076, 1095, 1323], ward, protector, echo), // Renata
  893: hero('ranged mana dash stealth', [1019, 1027, 1045, 1088, 1133], ult, burst), // Aurora
  895: hero('melee mana attack dash immobilize heal shield', [1077, 1019, 1047, 1344, 2010], critDuel, execute), // Nilah
  897: hero('melee mana dash immobilize shield attack', [1018, 1327, 1019, 3049, 3265], frost, wall), // KSante
  901: hero('ranged mana attack stack', [1204, 1996, 1048, 1113, 2024], spellCrit, spellBow), // Smolder
  902: hero('ranged mana shield heal immobilize', [3149, 2108, 2004, 1141, 1095], ward, moon), // Milio
  904: hero('melee mana attack dash immobilize', [1079, 2143, 1138, 1018, 1344], bruiser, trinity), // Zaahen
  910: hero('ranged mana immobilize shield', [1133, 1045, 1092, 1323, 1390], artillery, poke, control), // Hwei
  950: hero('melee mana dash pet', [1104, 1019, 1027, 1084, 1326], lethal, skirmish), // Naafiri
}

const empty = { traits: [], favorites: [], routes: [] }

export function heroPlan(championId) {
  return Number.isInteger(championId) ? roster[championId] || empty : empty
}
