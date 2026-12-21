using System.Collections.Frozen;
using System.Text;

namespace PrismWave_WinUI.Infrastructure;

/// <summary>
/// Pure managed Traditional-to-Simplified Chinese script normalizer with zero native P/Invoke.
/// Strictly preserves Japanese Hiragana/Katakana (U+3040..U+30FF) so WinUI and Avalonia fold identically.
/// </summary>
public static class ChineseScriptNormalizer
{
    // Paired (Traditional, Simplified) characters merged from GlowMusicTtmlLyrics.kt, TitleMetadataPolicy.kt,
    // and high-frequency CJK music/title/album/artist vocabulary. Each adjacent pair is strictly (trad, simp).
    private const string TradSimpPairs =
        "愛爱夢梦風风雲云聽听說说誰谁飛飞無无樂乐聲声時时間间記记憶忆遺遗" +
        "開开結结離离溫温獨独倫伦鄧邓陳陈傑杰張张學学孫孙蘇苏綠绿靜静劉刘" +
        "華华國国臺台檯台颱台語语點点畫画燈灯藍蓝紅红黃黄長长門门關关問问" +
        "題题難难過过錯错對对會会來来這这個个們们為为爲为與与讓让譲让給给" +
        "從从進进還还邊边遠远連连運运動动經经總总線线萬万葉叶變变戀恋歲岁" +
        "當当電电靈灵響响頭头願愿飄飘馬马驚惊體体魚鱼鳥鸟龍龙實实寫写寶宝" +
        "將将尋寻淚泪滿满熱热現现發发髮发盡尽儘尽確确禮礼種种節节簡简純纯" +
        "紙纸細细絕绝緣缘轉转輕轻雙双雜杂舊旧書书機机極极樣样樹树橋桥歡欢" +
        "歸归氣气決决沒没漢汉遊游準准滅灭潔洁濤涛燒烧環环產产異异盤盘眾众" +
        "碼码稱称穩稳窮穷競竞筆笔範范築筑簽签籤签籃篮納纳紛纷級级緊紧織织" +
        "繞绕繪绘繼继羅罗聯联聰聪職职勝胜脈脉腳脚脫脱臉脸臨临興兴舉举榮荣" +
        "藥药藝艺蘭兰處处虛虚號号虧亏蟲虫衛卫衝冲沖冲補补裝装裡里裏里製制" +
        "複复復复襲袭見见規规視视親亲覺觉覽览觀观觸触計计訊讯討讨訓训託托" +
        "設设許许訴诉詞词試试詩诗誠诚話话該该詳详認认誕诞誘诱誤误課课調调" +
        "談谈請请論论謎谜講讲謝谢證证識识譜谱譯译議议護护譽誉讀读讚赞贊赞" +
        "豐丰貝贝負负財财責责賢贤賣卖質质賞赏賴赖賺赚賽赛贈赠贏赢趕赶趙赵" +
        "跡迹蹤踪躍跃輪轮軟软較较載载輝辉輩辈輸输辭辞辯辩農农週周達达違违" +
        "遙遥適适遲迟遷迁選选邁迈邏逻郵邮鄉乡鄭郑鄰邻醜丑醫医釋释針针釣钓" +
        "鈴铃銀银銅铜銘铭銷销鋒锋錄录錢钱錦锦鍵键鍾钟鐘钟鎮镇鏡镜鐵铁鑑鉴" +
        "閃闪閉闭閏闰閒闲閣阁閱阅闊阔陣阵陰阴陸陆陽阳隊队階阶際际隨随險险" +
        "隱隐隻只雞鸡霧雾韓韩韻韵頁页頂顶項项順顺須须預预領领頻频顆颗額额" +
        "顏颜類类顧顾顯显飯饭飲饮飾饰飽饱餅饼養养館馆駐驻駕驾駛驶騎骑騙骗" +
        "騷骚驅驱驗验鬥斗鬧闹魯鲁鮮鲜鳳凤鳴鸣鴻鸿鶴鹤鷹鹰鹽盐麗丽麥麦黨党" +
        "齊齐齒齿齡龄龜龟壞坏壓压場场塊块堅坚執执夠够夾夹奪夺獎奖奮奋媽妈" +
        "娛娱嬰婴寧宁審审寬宽寵宠專专導导層层島岛師师帶带幣币幫帮廣广廳厅" +
        "應应懷怀態态戲戏戰战擁拥擇择擔担據据換换揮挥損损搖摇數数斷断權权" +
        "條条構构標标樓楼殘残潛潜濃浓濟济濱滨燦灿監监東东單单專专輯辑傷伤" +
        "麼么劇剧鋼钢嶼屿灣湾貓猫車车園园買买鎖锁習习業业傳传統统網网絡络" +
        "編编繽缤絢绚爛烂爍烁蕩荡盪荡滾滚燙烫煙烟塵尘櫻樱楓枫蓮莲駿骏瑋玮" +
        "澤泽軒轩凱凯瑩莹瑤瑶姍姗嫻娴強强偉伟慶庆聖圣貴贵嘆叹歎叹憤愤憂忧" +
        "鬱郁煩烦惱恼厭厌瘋疯癡痴惡恶貧贫賤贱艱艰災灾禍祸亂乱爭争敗败瞞瞒" +
        "償偿報报曉晓瞭了測测評评價价練练牽牵撫抚歷历曆历徑径彈弹撥拨擊击" +
        "箏筝簫箫鐺铛蕭萧謙谦騰腾潤润靚靓穎颖瀧泷詠咏駒驹費费豔艳蒨倩綺绮" +
        "貞贞盧卢韋韦楊杨懸悬彥彦後后僅仅優优儲储億亿儀仪傾倾偽伪僞伪備备" +
        "兩两冊册凍冻憑凭別别刪删創创劃划劍剑劑剂勞劳勢势勵励勸劝勻匀區区" +
        "協协卻却厲厉參参叢丛嗎吗喚唤喪丧喬乔嘗尝嘯啸嚴严囉啰囑嘱圓圆圖图" +
        "團团塗涂墊垫墜坠墮堕墳坟牆墙墾垦壘垒壽寿夥伙奧奥妝妆婦妇婭娅嬌娇" +
        "屆届屜屉屢屡屬属岡冈嶺岭嶽岳巔巅帥帅帳帐幀帧幹干幾几庫库廂厢廈厦" +
        "廚厨廠厂廢废彙汇匯汇徹彻憲宪憫悯憐怜懼惧懺忏慘惨慚惭慟恸慣惯懇恳" +
        "戶户拋抛掙挣掛挂採采掃扫揚扬搶抢撐撑撲扑擋挡擠挤擬拟擴扩擺摆擾扰" +
        "攝摄攤摊攪搅攬揽敵敌斂敛斃毙晉晋晝昼暈晕暉晖暢畅暫暂曖暧曠旷曬晒" +
        "朧胧槍枪樞枢樸朴樺桦橫横檔档檢检欄栏欽钦歐欧殞陨殼壳毀毁畢毕氈毡" +
        "淨净淺浅淵渊溝沟漁渔漲涨漸渐澀涩澆浇濁浊濕湿濫滥濺溅濾滤瀉泻瀏浏" +
        "瀕濒瀨濑瀾澜灑洒灘滩烏乌煥焕熾炽營营燭烛燼烬爐炉爺爷牘牍犧牺狀状" +
        "狹狭獄狱獅狮獸兽獻献獵猎瑣琐瑪玛璽玺瓊琼疊叠療疗癢痒皚皑皺皱盜盗" +
        "盞盏睜睁矚瞩矯矫礙碍礦矿礫砾礬矾礎础禱祷穀谷積积穫获竊窃竅窍篩筛" +
        "籌筹籠笼籬篱粵粤糧粮繫系係系糾纠紀纪約约紋纹紐纽紗纱紡纺紳绅紹绍" +
        "終终組组絨绒絲丝綁绑綜综維维綱纲綴缀綸纶綻绽綿绵緒绪緝缉締缔緩缓" +
        "緬缅緯纬縛缚縣县縫缝縮缩縱纵績绩繃绷纖纤繳缴續续纏缠纓缨纜缆罰罚" +
        "罷罢罵骂羈羁義义翹翘聞闻肅肃脅胁脹胀腦脑腫肿腸肠膚肤膠胶膩腻膽胆" +
        "臘腊臟脏艙舱艦舰蒼苍蓋盖薩萨螢萤蠟蜡蟬蝉覓觅訛讹訝讶訟讼訪访訣诀" +
        "詛诅詢询詫诧詭诡誇夸誣诬誼谊諾诺謀谋謂谓謊谎謠谣謹谨謬谬譚谭貢贡" +
        "貨货販贩貪贪貫贯貶贬貸贷貼贴貿贸賀贺賄贿賃赁資资賈贾賊贼賓宾賜赐" +
        "賠赔賦赋賬账賭赌購购贖赎趨趋踐践踴踊軀躯軌轨軍军軸轴輔辅輛辆轟轰" +
        "遜逊遼辽醞酝鈣钙鈍钝鈔钞鈕钮鈞钧銜衔銳锐鋁铝鋤锄鋪铺鋰锂鋸锯錐锥" +
        "錨锚錫锡鍋锅鍛锻鑽钻悶闷閘闸閨闺閩闽閥阀閻阎闆板闡阐闢辟頑顽頓顿" +
        "頒颁頌颂頗颇顛颠飼饲餌饵饒饶餃饺餓饿餘余馮冯馴驯馳驰駁驳駝驼驕骄" +
        "驛驿驟骤鬆松鮑鲍鮭鲑鯨鲸鯉鲤鱗鳞鴉鸦鴨鸭鵝鹅鵑鹃鵬鹏鷗鸥鸞鸾麵面" +
        "齋斋龐庞龔龚於于佈布佔占迴回眞真";

    private static readonly FrozenDictionary<char, char> TradToSimpMap = BuildMap();

    internal static int MappingCount => TradToSimpMap.Count;

    private static FrozenDictionary<char, char> BuildMap()
    {
        var dict = new Dictionary<char, char>(TradSimpPairs.Length / 2);
        for (var i = 0; i + 1 < TradSimpPairs.Length; i += 2)
        {
            var trad = TradSimpPairs[i];
            var simp = TradSimpPairs[i + 1];

            // Strictly protect Japanese Hiragana and Katakana (U+3040..U+30FF).
            if (IsJapaneseKana(trad) || trad == simp)
            {
                continue;
            }

            dict.TryAdd(trad, simp);
        }

        return dict.ToFrozenDictionary();
    }

    /// <summary>
    /// Converts Traditional Chinese characters to Simplified Chinese using a pure managed mapping table.
    /// Japanese Kana (U+3040..U+30FF) and non-mapped characters are preserved untouched.
    /// </summary>
    public static string ToSimplified(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var hasPotentialHan = false;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] >= '\u3400')
            {
                hasPotentialHan = true;
                break;
            }
        }

        if (!hasPotentialHan)
        {
            return value;
        }

        StringBuilder? builder = null;
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (!IsJapaneseKana(ch) && TradToSimpMap.TryGetValue(ch, out var simplified))
            {
                builder ??= new StringBuilder(value.Length).Append(value, 0, i);
                builder.Append(simplified);
            }
            else if (builder is not null)
            {
                builder.Append(ch);
            }
        }

        return builder is null ? value : builder.ToString();
    }

    /// <summary>
    /// Applies Unicode NFKC normalization followed by Traditional-to-Simplified Chinese folding.
    /// </summary>
    public static string NormalizeNfkcSimplified(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (Ascii.IsValid(value))
        {
            return value;
        }

        var nfkc = value.Normalize(NormalizationForm.FormKC);
        return ToSimplified(nfkc);
    }

    /// <summary>
    /// Returns true if the text contains any CJK Unified Ideograph, Kana, or Hangul Syllable.
    /// </summary>
    public static bool ContainsCjk(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        for (var i = 0; i < value.Length; i++)
        {
            if (IsCjkChar(value[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsJapaneseKana(char ch) => ch is >= '\u3040' and <= '\u30FF';

    private static bool IsCjkChar(char ch) =>
        ch is (>= '\u3040' and <= '\u30FF')
            or (>= '\u3400' and <= '\u4DBF')
            or (>= '\u4E00' and <= '\u9FFF')
            or (>= '\uF900' and <= '\uFAFF')
            or (>= '\uAC00' and <= '\uD7AF');
}
