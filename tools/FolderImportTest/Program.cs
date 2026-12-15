using System.IO;
using System.Text;
using PromptPanel.Services;

namespace FolderImportTest;

/// <summary>
/// 隔离验证 LibraryStore.ImportFolder：读取 .txt / .md，文件名 → 标题，内容 → 内容。
/// 数据目录由 PROMPTPANEL_HOME 指向临时目录，不会碰用户真实的 prompt 库。
/// </summary>
internal static class Program
{
    private static int Main()
    {
        var sample = Path.Combine(Path.GetTempPath(), "pp-import-sample");
        var home = Path.Combine(Path.GetTempPath(), "pp-import-home");
        SafeDelete(sample);
        SafeDelete(home);
        Directory.CreateDirectory(sample);
        Directory.CreateDirectory(Path.Combine(sample, "sub"));

        // 1) 普通 UTF-8 md
        File.WriteAllText(Path.Combine(sample, "周报润色.md"),
            "请把下面这段工作记录改写成结构清晰的周报：\n\n{selection}", new UTF8Encoding(false));

        // 2) 普通 UTF-8 txt
        File.WriteAllText(Path.Combine(sample, "翻译成中文.txt"),
            "请把下面的内容翻译成简体中文，只输出译文。", new UTF8Encoding(false));

        // 3) GBK 编码（国内常见），验证编码回退
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllText(Path.Combine(sample, "GBK编码测试.txt"),
            "这是一段用 GBK 保存的中文内容。", Encoding.GetEncoding("gb18030"));

        // 4) 空文件，应被跳过
        File.WriteAllText(Path.Combine(sample, "空文件.txt"), "   \r\n");

        // 5) 不支持的扩展名，应被忽略
        File.WriteAllText(Path.Combine(sample, "忽略我.docx"), "binary-ish");

        // 6) 子文件夹里的条目，只有 recursive 才会读到
        File.WriteAllText(Path.Combine(sample, "sub", "子目录条目.md"),
            "我是子文件夹里的 prompt。", new UTF8Encoding(false));

        // 7) 与已有条目重名，应被跳过
        File.WriteAllText(Path.Combine(sample, "重复标题.md"), "我是重复的。", new UTF8Encoding(false));

        Console.WriteLine($"sample dir: {sample}");
        Console.WriteLine($"home  dir : {home}");
        Console.WriteLine();

        var store = new LibraryStore();
        store.Items.Add(new PromptPanel.Models.PromptItem
        {
            Title = "重复标题",
            Content = "已存在的条目",
            Order = 0
        });

        Console.WriteLine("=== 第一轮：不递归 ===");
        var r1 = store.ImportFolder(sample, recursive: false);
        Print(r1);
        Dump(store);

        Console.WriteLine("=== 第二轮：同一文件夹再导一次（应全部判重）===");
        var r2 = store.ImportFolder(sample, recursive: false);
        Print(r2);

        Console.WriteLine("=== 第三轮：递归（应补上子目录条目）===");
        var r3 = store.ImportFolder(sample, recursive: true);
        Print(r3);
        Dump(store);

        // 断言
        var ok = true;
        ok &= Check("第一轮新增 3 项", r1.Added == 3);
        ok &= Check("第一轮跳过 1 个空文件", r1.Empty == 1);
        ok &= Check("第一轮跳过 1 个重名", r1.Duplicate == 1);
        ok &= Check("第一轮无读取失败", r1.Failed == 0);
        ok &= Check("第二轮新增 0 项", r2.Added == 0);
        ok &= Check("第二轮判重 4 项", r2.Duplicate == 4);
        ok &= Check("第三轮递归新增 1 项", r3.Added == 1);
        ok &= Check("不支持的扩展名被忽略", store.Items.All(i => i.Title != "忽略我"));

        var gbk = store.Items.FirstOrDefault(i => i.Title == "GBK编码测试");
        ok &= Check("GBK 文件解码正确", gbk != null && gbk.Content.Contains("这是一段用 GBK 保存的中文内容。"));

        var imported = store.Items.FirstOrDefault(i => i.Title == "周报润色");
        ok &= Check("内容原样保留（含变量与换行）",
            imported != null && imported.Content.Contains("{selection}") && imported.Content.Contains("\n"));
        ok &= Check("其余字段留空",
            imported != null && string.IsNullOrEmpty(imported.Description) &&
            string.IsNullOrEmpty(imported.Group) && imported.Tags.Count == 0 && !imported.Pinned);

        Console.WriteLine();
        Console.WriteLine(ok ? "ALL CHECKS PASSED" : "SOME CHECKS FAILED");
        return ok ? 0 : 1;
    }

    private static void Print(FolderImportResult r) =>
        Console.WriteLine($"  added={r.Added} duplicate={r.Duplicate} empty={r.Empty} failed={r.Failed}");

    private static void Dump(LibraryStore store)
    {
        Console.WriteLine("  库内条目：");
        foreach (var item in store.Items)
        {
            var preview = item.Content.Replace("\r", "\\r").Replace("\n", "\\n");
            if (preview.Length > 46) preview = preview[..46] + "…";
            Console.WriteLine($"    · title='{item.Title}' desc='{item.Description}' group='{item.Group}' " +
                              $"tags={item.Tags.Count} pinned={item.Pinned} content=\"{preview}\"");
        }
        Console.WriteLine();
    }

    private static bool Check(string name, bool condition)
    {
        Console.WriteLine($"  [{(condition ? "PASS" : "FAIL")}] {name}");
        return condition;
    }

    private static void SafeDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* ignore */ }
    }
}
