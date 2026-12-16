using Dalamud;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Plugin;
using System;

namespace BOCCHI;

internal static class BocchiFont
{
    // Only merge the characters used by this plugin. Keep the user's base size and icon glyphs.
    private const string Characters = "●一上下不且並中主久之乘也了事二于互些亞亡交享人仇介仍他代令以件任仿伊伍伯估伴伺但位低住佔何作你使來例依便保修個們倒候值偏停側偵偶備傲傳傷僅像僧優儲元充兇先光克免兔入內全兩共其具典再冰冷凱出分切列初判別刪到制刷刺刻則剌前剛剩剪副割劃劍劑力功加动助動務勢勾勿包化北匯區半南卜占卡印危即卻原厭去參及反取受叛口古另只召可台右合同名向君吟否含吹告周呼命和咒品員哪唯商問啟喚單嘆器四回因困圈國圍園圓圖團土在地址坐坦型城域執基報場塔塞填增壁壇壞壤士外多夜大天太央失奇套奪女好如妖姆始姿威嬌子存孤它守安完定宝家容密察實寶寻导封射將尋對導小少尚就尼屍展層屬岛島嶼巡工左巨差己已師帶常幣平幸幾庇序店度座廊廓延建开式引弗強彈彌形影往征待後徑得從復循德心必忍志忙快忽怒急性怨怪恢恨息悲惡愛態慘慮憤應戈成或戰戲所扇手才打找承技把抖抵拉拐招括持指按挑挖换据掃掉排掙採探接控推提插換援搜撒撕撤播擁擇擊操據擬收改攻放效救敗数整敵數文料斧斯新斷方於施旁日明昏易映是显時普景晶暗暫暴更書替最會月有服期木未本杜束板林果架柏染查校根格條棄植業極概槍樓標模樣橙機檔檢檻次欺歌歐止正此步武歧歷死殊殘段殺母每毒比氣水求污決沒沖沼沿法泥洛洞活派流浪海涅消添清減測渲游湧源準滾滿潛潮澤濕火炸為無然熱營爆爪爾牆版牌牛物特犯狀狂狗狼猎猛獅獨獲獵獸率王玩珊珠現球理瑟環瓣生產用由甲申界留略畫異當疾癲發白百的益盜監盤目直相盾看瞳知石碌碎碑確碼礎礙示社祈神祭禁福禱秒秘移程稍種稱穴空穿突窗窟窩立站章符第筆等策算管箱節範簡簿米精紀約紅納純級素索紫終組結絕給統綁經綠網緊緒線緣編緩練總繁繞繪繼續级统综罐置罰羅美群老考者而耐聊聚職胡能脅脫腐腦膏臨自至致與舊舞航色艷艾花苗若莉莎菲萝落蔔蔛藍藏藥蘇蘿處號蛇蛛蜘血行術街衛衝表被裂補裝裡製複襲西要規視覽觀角解觸言計訊記設許診詛詞試詩話該認誘語誤說調請諾識警議護讀變讓计设试调負貨販責買費貼資賊賣質賴購赤走起超趕趨足跑距跟跡路跳蹤躍身躲軍較載輔輪輸轉辅运近返迪追退送逆透逐途這通速造連進逾遁遇遊運遍過道達遠適遭遲選遺避還邊邪部都配醒釁重野量金鈕鈴銀銅錄錢錯鍵鎖鐘長門閃閉開間關阱防阿附限除陶陷隅隊階隔隙障隨險隱隻集雙雜離雪零雷需靈青非靠面音響項順須預領頭頻題額顎顏類顯風飛食餘首馬馭駕騎驗骸髓體高鬥鬼魂魔魚魯鯊鳥鳴鷲麗黃黑點齒龍龜";
    private static IFontHandle? font;

    internal static void Initialize(IDalamudPluginInterface pi)
    {
        var ranges = new ushort[Characters.Length * 2 + 1];
        for (var i = 0; i < Characters.Length; i++)
            ranges[i * 2] = ranges[i * 2 + 1] = Characters[i];

        font = pi.UiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
        {
            var size = pi.UiBuilder.FontDefaultSizePx;
            var baseFont = tk.AddDalamudDefaultFont(size);
            tk.AddDalamudAssetFont(DalamudAsset.NotoSansCjkMedium, new SafeFontConfig
            {
                SizePx = size,
                MergeFont = baseFont,
                GlyphRanges = ranges,
            });
        }));
    }

    internal static IDisposable? Push() => font?.Push();

    internal static void Dispose()
    {
        font?.Dispose();
        font = null;
    }
}
