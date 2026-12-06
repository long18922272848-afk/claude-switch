using System;
using System.Globalization;

namespace ClaudeAccountSync
{
    internal sealed class TokenComparison
    {
        readonly string template;
        internal readonly long TokensPerUnit;
        internal readonly string Basis;

        internal TokenComparison(long tokensPerUnit, string template, string basis)
        {
            TokensPerUnit = tokensPerUnit;
            this.template = template;
            Basis = basis;
        }

        internal string Format(long total)
        {
            if (total == 0) return "这段时间还没有 Token，故事留给下一句。";
            decimal units = (decimal)total / TokensPerUnit;
            string figure;
            if (units < 0.01m)
                figure = "1/" + Math.Round((decimal)TokensPerUnit / total).ToString("N0", CultureInfo.InvariantCulture);
            else if (units >= 1000000000000m)
                figure = (units / 1000000000000m).ToString("0.##", CultureInfo.InvariantCulture) + "万亿";
            else if (units >= 100000000m)
                figure = (units / 100000000m).ToString("0.##", CultureInfo.InvariantCulture) + "亿";
            else if (units >= 10000m)
                figure = (units / 10000m).ToString("0.##", CultureInfo.InvariantCulture) + "万";
            else
                figure = units.ToString("0.##", CultureInfo.InvariantCulture);
            return string.Format(CultureInfo.InvariantCulture, template, figure);
        }
    }

    internal sealed class TokenComparisonDeck
    {
        static readonly TokenComparison[] Comparisons = {
            new TokenComparison(22000, "摞在床头，大约是 {0} 本《小王子》。",
                "英文版约 16,534 词，按每 Token 约 0.75 个英文词粗估，每本取 22,000 Token。"),
            new TokenComparison(20, "借李白的《静夜思》作尺子，这段用量约有 {0} 首诗那么长。",
                "《静夜思》正文四句，每句五字。按一字一枚 Token 估算，每首计 20 Token。"),
            new TokenComparison(1000, "从「天地玄黄」抄到「焉哉乎也」，《千字文》约能抄 {0} 遍。",
                "《千字文》正文一千字。按一字一枚 Token 估算，每遍计 1,000 Token。"),
            new TokenComparison(50, "把问候寄给远方，约能写满 {0} 张明信片。",
                "假设每张写五十字，按一字一枚 Token 估算，每张计 50 Token。"),
            new TokenComparison(400, "铺开方格稿纸，大约能填满 {0} 张。",
                "每张稿纸取 20 行、每行 20 格，每格放一枚 Token，一张共 400 Token。"),
            new TokenComparison(3000, "茶馆今夜开讲，这些 Token 够说书先生讲约 {0} 回。",
                "假设每回说书用 3,000 Token，讲完一回才来一句「且听下回分解」。"),
            new TokenComparison(100000, "要是侦探小说每本破一桩案，这些篇幅约够破 {0} 桩。",
                "假设一部侦探小说十万字，一字按一枚 Token 算，一桩案子计 100,000 Token。"),
            new TokenComparison(36500, "每天记一百字，约够把日记写上 {0} 年。",
                "按一字一枚 Token、每年 365 天估算，一年的日记计 36,500 Token。"),
            new TokenComparison(28800, "让猫咪接手键盘，约得给它排 {0} 个夜班。",
                "假设猫爪每秒敲出一枚 Token，每个夜班八小时，合计 28,800 Token。"),
            new TokenComparison(365, "把每枚 Token 封进一个盲盒，一天拆一个，约能拆 {0} 年。",
                "每天拆一枚，每年按 365 天计算，一年的盲盒装 365 Token。"),
            new TokenComparison(64, "一枚 Token 占一格，约能铺满 {0} 张国际象棋盘。",
                "国际象棋盘有八行八列。每格放一枚 Token，一张棋盘共放 64 Token。"),
            new TokenComparison(8294400, "把 Token 当像素，约能点亮 {0} 幅 4K 星空图。",
                "画面取 3,840 × 2,160 像素，每个像素分一枚 Token，每幅共 8,294,400 Token。"),
            new TokenComparison(32, "每枚 Token 踩一拍，这段副歌约能循环 {0} 遍。",
                "假设副歌长八小节，每小节四拍，一遍共 32 拍，计 32 Token。"),
            new TokenComparison(180, "每秒数一枚 Token，够依次泡好约 {0} 碗三分钟面。",
                "每碗单独计时三分钟，每秒数一枚，泡好一碗计 180 Token。"),
            new TokenComparison(10000, "如果 Token 是雨滴，约能接满 {0} 瓶雨。",
                "假设一枚 Token 是一滴 0.05 毫升的雨，一个 500 毫升的瓶子能接 10,000 滴。"),
            new TokenComparison(288, "把这些 Token 写进运行日志，约能刷过 {0} 屏终端。",
                "假设终端每屏显示 24 行、每行 12 Token，每屏共 288 Token。"),
            new TokenComparison(129600, "让每枚 Token 客串一帧，约能演完 {0} 部电影。",
                "每部电影按 90 分钟、每秒 24 帧估算，每帧一枚，共 129,600 Token。"),
            new TokenComparison(40000000000L, "一枚 Token 走一毫米，沿赤道约能走 {0} 圈。",
                "地球赤道周长粗取四万公里。每枚 Token 走一毫米，一圈约需 400 亿 Token。")
        };

        readonly TokenComparison[] order = (TokenComparison[])Comparisons.Clone();
        readonly Random random = new Random(Guid.NewGuid().GetHashCode());
        int position = Comparisons.Length;
        TokenComparison previous;

        internal static int Count { get { return Comparisons.Length; } }

        internal TokenComparison Next()
        {
            if (position == order.Length)
            {
                for (int i = order.Length - 1; i > 0; i--)
                    Swap(i, random.Next(i + 1));
                if (order.Length > 1 && order[0] == previous)
                    Swap(0, random.Next(1, order.Length));
                position = 0;
            }
            previous = order[position++];
            return previous;
        }

        void Swap(int left, int right)
        {
            TokenComparison item = order[left];
            order[left] = order[right];
            order[right] = item;
        }
    }
}
