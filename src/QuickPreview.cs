using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace DeskOrganizer
{
    internal sealed class PreviewData : IDisposable
    {
        internal string Detail = "";
        internal string[] Rows;
        internal Bitmap Image;
        internal int Pages = 1;
        public void Dispose() { if (Image != null) Image.Dispose(); }

        static T Finish<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            while (op.Status == Windows.Foundation.AsyncStatus.Started) Thread.Sleep(12);
            return op.GetResults();
        }

        static PreviewData ReadPdf(string path, int page)
        {
            var file = Finish(StorageFile.GetFileFromPathAsync(path));
            using (var stream = Finish(file.OpenReadAsync()))
            {
                var doc = Finish(PdfDocument.LoadFromStreamAsync(stream));
                using (var sheet = doc.GetPage((uint)page))
                using (var buffer = new InMemoryRandomAccessStream())
                {
                    var size = sheet.Size;
                    double scale = Math.Min(1900.0 / size.Width, 2400.0 / size.Height);
                    var opts = new PdfPageRenderOptions {
                        DestinationWidth = (uint)Math.Max(1, size.Width * scale),
                        DestinationHeight = (uint)Math.Max(1, size.Height * scale)
                    };
                    var render = sheet.RenderToStreamAsync(buffer, opts);
                    while (render.Status == Windows.Foundation.AsyncStatus.Started) Thread.Sleep(12);
                    render.GetResults();
                    buffer.Seek(0);
                    var reader = new DataReader(buffer.GetInputStreamAt(0));
                    var bytes = new byte[Finish(reader.LoadAsync((uint)buffer.Size))];
                    reader.ReadBytes(bytes);
                    reader.DetachStream();
                    reader.Dispose();
                    using (var input = new MemoryStream(bytes))
                    using (var image = new Bitmap(input))
                        return new PreviewData { Image = new Bitmap(image), Pages = (int)doc.PageCount,
                            Detail = String.Format("PDF    ·    第 {0} / {1} 页", page + 1, doc.PageCount) };
                }
            }
        }

        static readonly string[] TextTypes = {
            ".txt",".log",".md",".csv",".tsv",".ini",".cfg",".json",".xml",".yaml",".yml",
            ".html",".htm",".css",".js",".ts",".py",".sql",".rs",".c",".cpp",".cs",".h",
            ".toml",".bat",".ps1",".srt",".svg",".gitignore",".conf"
        };

        internal static string SizeLabel(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1048576) return (bytes / 1024.0).ToString("0.#") + " KB";
            if (bytes < 1073741824) return (bytes / 1048576.0).ToString("0.#") + " MB";
            return (bytes / 1073741824.0).ToString("0.##") + " GB";
        }

        static PreviewData Lines(string title, IEnumerable<string> rows)
        {
            return new PreviewData { Detail = title, Rows = rows.Take(600)
                .Select(r => r.Length > 800 ? r.Substring(0,800) + "…" : r).ToArray() };
        }

        static PreviewData Text(Stream input)
        {
            byte[] bytes = new byte[Math.Min(input.Length, 128 * 1024)];
            int n = 0, read;
            while (n < bytes.Length && (read = input.Read(bytes, n, bytes.Length - n)) > 0) n += read;
            string text;
            try
            {
                using (var reader = new StreamReader(new MemoryStream(bytes, 0, n), new UTF8Encoding(false,true), true))
                    text = reader.ReadToEnd();
            }
            catch (DecoderFallbackException) { text = Encoding.GetEncoding(936).GetString(bytes, 0, n); }
            var list = new List<string>();
            using (var r = new StringReader(text))
            {
                string row;
                while (list.Count < 600 && (row = r.ReadLine()) != null)
                {
                    row = row.Replace("\t", "    ").Replace('\0', ' ');
                    list.Add(row);
                }
            }
            return Lines(input.Length > n || list.Count == 600 ? "文本节选" : "文本", list);
        }

        // Read only the XML parts we display. Never extract files, follow links, or run macros.
        static XElement Part(ZipArchive archive, string name)
        {
            var part = archive.GetEntry(name);
            if (part == null || part.Length > 6 * 1024 * 1024) throw new InvalidDataException();
            var settings = new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = 6 * 1024 * 1024
            };
            using (var input = part.Open())
            using (var reader = XmlReader.Create(input, settings))
                return XElement.Load(reader);
        }

        static string Runs(XElement el)
        {
            return String.Concat(el.Descendants().Where(x => x.Name.LocalName == "t").Select(x => x.Value));
        }

        static PreviewData Document(Stream input, string ext)
        {
            using (var zip = new ZipArchive(input, ZipArchiveMode.Read))
            {
                if (ext == ".zip")
                    return Lines("压缩包    ·    " + zip.Entries.Count + " 项",
                        zip.Entries.Select(e => e.FullName + "    " + SizeLabel(e.Length)));
                if (ext == ".docx")
                    return Lines("Word    ·    正文节选", Part(zip, "word/document.xml").Descendants()
                        .Where(x => x.Name.LocalName == "p").Select(Runs));
                if (ext == ".pptx")
                {
                    var slides = new List<string>();
                    for (int i=1; i<=15; i++) {
                        string path = "ppt/slides/slide" + i + ".xml";
                        if (zip.GetEntry(path) == null) break;
                        slides.Add("第 " + i + " 页");
                        slides.AddRange(Part(zip, path).Descendants()
                            .Where(x => x.Name.LocalName == "p").Take(40).Select(Runs));
                        slides.Add("");
                    }
                    return Lines("PowerPoint    ·    文字节选", slides);
                }
                string[] strings = zip.GetEntry("xl/sharedStrings.xml") == null ? new string[0] :
                    Part(zip, "xl/sharedStrings.xml").Elements().Select(Runs).ToArray();
                var sheet = Part(zip, "xl/worksheets/sheet1.xml");
                var data = new List<string>();
                foreach (var row in sheet.Descendants().Where(x => x.Name.LocalName == "row").Take(300))
                {
                    var cells = new List<string>();
                    foreach (var cell in row.Elements().Where(x => x.Name.LocalName == "c").Take(24))
                    {
                        string type = (string)cell.Attribute("t");
                        string value = (string)cell.Element(cell.Name.Namespace + "v") ?? "";
                        int id;
                        if (type == "s" && Int32.TryParse(value,out id) && id>=0 && id<strings.Length)
                            value = strings[id];
                        else if (type == "inlineStr") value = Runs(cell);
                        if (value.Length > 100) value = value.Substring(0,100) + "…";
                        cells.Add(value.Replace("\n"," "));
                    }
                    data.Add(String.Join("    │    ", cells));
                }
                return Lines("Excel    ·    工作表 1 · 数据节选", data);
            }
        }

        static PreviewData Picture(Stream input)
        {
            using (var src = System.Drawing.Image.FromStream(input, true, false))
            {
                if ((long)src.Width * src.Height > 80000000) throw new InvalidDataException();
                if (src.PropertyIdList.Contains(0x112))
                {
                    int rotation = src.GetPropertyItem(0x112).Value[0];
                    if (rotation == 6) src.RotateFlip(RotateFlipType.Rotate90FlipNone);
                    if (rotation == 8) src.RotateFlip(RotateFlipType.Rotate270FlipNone);
                    if (rotation == 3) src.RotateFlip(RotateFlipType.Rotate180FlipNone);
                }
                double scale = Math.Min(1.0, 2560.0 / Math.Max(src.Width,src.Height));
                var dest = new Bitmap(Math.Max(1,(int)(src.Width*scale)), Math.Max(1,(int)(src.Height*scale)));
                using (Graphics g = Graphics.FromImage(dest)) {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(src,0,0,dest.Width,dest.Height);
                }
                return new PreviewData { Image = dest, Detail = src.Width + " × " + src.Height + " 像素" };
            }
        }

        internal static PreviewData Load(string path, int page)
        {
            try
            {
                var attr = File.GetAttributes(path);
                if (((int)attr & (0x1000 | 0x40000 | 0x400000)) != 0)
                    return Lines("云端文件", new[] { "请先将文件下载到本机。" });
                if ((attr & System.IO.FileAttributes.Directory) != 0)
                {
                    var entries = Directory.EnumerateFileSystemEntries(path).Take(201).ToArray();
                    return Lines("文件夹    ·    " + (entries.Length>200?"前 200":entries.Length.ToString())+" 项",
                        entries.Take(200).Select(p => Path.GetFileName(p)));
                }
                var file = new FileInfo(path);
                string ext = file.Extension.ToLowerInvariant();
                string size = SizeLabel(file.Length);
                PreviewData result;
                if (file.Length > 128L * 1024 * 1024 && !TextTypes.Contains(ext))
                    return Lines(size, new[] {"文件较大，已跳过内容预览。", path});
                if (ext == ".pdf") result = ReadPdf(path, page);
                else if (TextTypes.Contains(ext) || new[]{".png",".jpg",".jpeg",".gif",".bmp",".tif",".tiff",".ico",
                    ".docx",".xlsx",".pptx",".zip"}.Contains(ext))
                {
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (TextTypes.Contains(ext)) result = Text(stream);
                        else if (new[]{".docx",".xlsx",".pptx",".zip"}.Contains(ext)) result = Document(stream,ext);
                        else result = Picture(stream);
                    }
                }
                else return Lines(size, new[] { "文件信息", "", "位置    " + file.DirectoryName,
                    "修改    " + file.LastWriteTime.ToString("yyyy-MM-dd  HH:mm"), "", "此格式暂不支持内容预览。" });
                result.Detail += "    ·    " + size;
                return result;
            }
            catch (UnauthorizedAccessException) { return Lines("无法访问",new[]{"没有读取权限。"}); }
            catch (FileNotFoundException) { return Lines("文件不存在",new[]{"文件可能已被移动或删除。"}); }
            catch (Exception) { return Lines("无法预览",new[]{"文件可能已加密、损坏、正在使用或暂时无法读取。"}); }
        }
    }

    public static class PreviewEntryPoint
    {
        // Invoked by the same DeskGrid.exe CLR host as file archiving.
        public static int Run(string position)
        {
            int code = 0;
            var ui = new Thread(delegate() {
                try {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    var xy = position.Split(',');
                    var point = new Point(Int32.Parse(xy[0]), Int32.Parse(xy[1]));
                    using (var form = new PreviewWindow(point)) Application.Run(form);
                } catch (Exception) { code = 1; }
            });
            ui.SetApartmentState(ApartmentState.STA);
            ui.Start();
            ui.Join();
            return code;
        }
    }

    internal sealed class PreviewWindow : Form
    {
        static readonly Color Ink = Color.FromArgb(239,243,250);
        static readonly Color Muted = Color.FromArgb(164,176,194);
        static readonly Color Accent = Color.FromArgb(115,202,252);
        readonly float scale;
        readonly Font titleFont, normal, small;
        PreviewData content;
        string path = "";
        int offset, page, version;
        bool loading, hotClose;
        int P(int value) { return (int)Math.Round(value * scale); }
        int VisibleLines { get { return Math.Max(1,(ClientSize.Height-P(134))/P(26)); } }
        Rectangle CloseBox { get { return new Rectangle(ClientSize.Width-P(52),P(14),P(36),P(36)); } }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams {
            get {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80; // no activate, tool window
                return cp;
            }
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }
            base.WndProc(ref m);
        }
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd,int key,ref int value,int length);
        [DllImport("Shcore.dll")]
        static extern int GetDpiForMonitor(IntPtr monitor,int type,out uint x,out uint y);
        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromPoint(Point point,int fallback);

        internal PreviewWindow(Point point)
        {
            var area = Screen.FromPoint(point).WorkingArea;
            uint x, y;
            scale = GetDpiForMonitor(MonitorFromPoint(point,2),0,out x,out y)==0 ? x/96f : 1f;
            titleFont = new Font("Microsoft YaHei UI",P(16),FontStyle.Bold,GraphicsUnit.Pixel);
            normal = new Font("Microsoft YaHei UI",P(15),FontStyle.Regular,GraphicsUnit.Pixel);
            small = new Font("Microsoft YaHei UI",P(12),FontStyle.Regular,GraphicsUnit.Pixel);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            ShowInTaskbar = false;
            TopMost = true;
            Text = "快速预览";
            BackColor = Color.FromArgb(31,35,43);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            int width = Math.Min(P(860),area.Width*89/100), height = Math.Min(P(680),area.Height*86/100);
            Bounds = new Rectangle(area.Left+(area.Width-width)/2,area.Top+(area.Height-height)/2,width,height);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            int round = 2;
            DwmSetWindowAttribute(Handle,33,ref round,4);
            // Read file names only from the launching process. EOF closes this instance.
            Task.Run(delegate {
                try {
                    using (var input = new StreamReader(Console.OpenStandardInput(),Encoding.UTF8)) {
                        string line;
                        while ((line = input.ReadLine()) != null) {
                            string requested = line;
                            BeginInvoke(new Action(delegate { ShowFile(requested,0); }));
                        }
                    }
                } catch (IOException) { }
                catch (InvalidOperationException) { return; }
                try { BeginInvoke(new Action(Close)); } catch (InvalidOperationException) { }
            });
        }

        // Debounce held arrow keys. Discard late reads, including slow network replies.
        readonly SemaphoreSlim readers = new SemaphoreSlim(2);
        async void ShowFile(string file, int index)
        {
            int v = ++version;
            path = file;
            Text = "快速预览 · " + Path.GetFileName(file);
            page = index;
            offset = 0;
            loading = true;
            if (content != null) { content.Dispose(); content = null; }
            Invalidate();
            await Task.Delay(55);
            if (v != version || IsDisposed) return;
            await readers.WaitAsync();
            try {
                if (v != version || IsDisposed) return;
                var data = await Task.Run(() => PreviewData.Load(file,index));
                if (v != version || IsDisposed) { data.Dispose(); return; }
                if (data.Rows != null) data.Rows = Wrap(data.Rows);
                content = data;
                loading = false;
                Invalidate();
            } finally { readers.Release(); }
        }

        // Keep long paragraphs and spreadsheet rows readable at high display scaling.
        string[] Wrap(string[] rows)
        {
            var lines = new List<string>();
            int width = Math.Max(P(80), ClientSize.Width-P(50));
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            foreach (string row in rows)
            {
                string rest = row;
                while (rest.Length>1 && TextRenderer.MeasureText(rest,normal,new Size(Int32.MaxValue,Int32.MaxValue),flags).Width>width)
                {
                    int lo=1, hi=rest.Length;
                    while (hi-lo>1)
                    {
                        int mid=(lo+hi)/2;
                        if (TextRenderer.MeasureText(rest.Substring(0,mid),normal,new Size(Int32.MaxValue,Int32.MaxValue),flags).Width>width)
                            hi=mid;
                        else lo=mid;
                    }
                    if (Char.IsHighSurrogate(rest[lo-1])) lo=lo==1 ? 2 : lo-1;
                    lines.Add(rest.Substring(0,lo));
                    rest=rest.Substring(lo);
                    if (lines.Count>=1200) return lines.ToArray();
                }
                lines.Add(rest);
                if (lines.Count>=1200) break;
            }
            return lines.ToArray();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (loading || content == null || e.Delta == 0) return;
            int dir = -Math.Sign(e.Delta);
            if (content.Pages > 1) {
                int next = Math.Max(0,Math.Min(content.Pages-1,page+dir));
                if (next != page) ShowFile(path,next);
            } else if (content.Rows != null) {
                offset = Math.Max(0,Math.Min(content.Rows.Length-VisibleLines,offset+dir*3));
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool hot = CloseBox.Contains(e.Location);
            if (hot != hotClose) { hotClose = hot; Invalidate(CloseBox); }
        }
        protected override void OnMouseLeave(EventArgs e) { hotClose = false; Invalidate(CloseBox); }
        protected override void OnMouseDown(MouseEventArgs e) { if (CloseBox.Contains(e.Location)) Close(); }
        protected override bool ProcessCmdKey(ref Message m, Keys key)
        {
            if (key == Keys.Space || key == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref m,key);
        }
        static void Draw(Graphics g, string text, Font font, Color color, Rectangle r, bool right = false)
        {
            TextRenderer.DrawText(g,text,font,r,color,TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|
                TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding|
                (right ? TextFormatFlags.Right : TextFormatFlags.Left));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g=e.Graphics;
            int w=ClientSize.Width,h=ClientSize.Height,pad=P(24);
            var body = new Rectangle(1,P(73),w-2,h-P(116));
            using(var fill = new SolidBrush(Color.FromArgb(22,25,31))) g.FillRectangle(fill,body);
            using(var border = new Pen(Color.FromArgb(77,84,96))) g.DrawRectangle(border,0,0,w-1,h-1);
            Draw(g,Path.GetFileName(path).Length==0?path:Path.GetFileName(path),titleFont,Ink,
                 new Rectangle(pad,P(11),w-P(95),P(26)));
            Draw(g,loading || content==null?"正在读取…":content.Detail,small,Muted,
                 new Rectangle(pad,P(38),w-P(95),P(22)));
            var c=CloseBox;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            if (hotClose) using(var brush = new SolidBrush(Color.FromArgb(56,63,77))) g.FillEllipse(brush,c);
            using(var pen=new Pen(Ink,1.5f*scale)) {
                c.Inflate(-P(12),-P(12));
                g.DrawLine(pen,c.Left,c.Top,c.Right,c.Bottom);
                g.DrawLine(pen,c.Left,c.Bottom,c.Right,c.Top);
            }
            string status = "快速预览";
            if (content!=null && content.Image!=null) {
                var image = content.Image;
                double fit = Math.Min((body.Width-P(28))/(double)image.Width,(body.Height-P(28))/(double)image.Height);
                fit = Math.Min(fit,2.0);
                int iw=Math.Max(1,(int)(image.Width*fit)), ih=Math.Max(1,(int)(image.Height*fit));
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.DrawImage(image,(w-iw)/2,body.Top+(body.Height-ih)/2,iw,ih);
                if (content.Pages>1) status="滚轮翻页";
            }
            if (content!=null && content.Rows!=null) {
                var rows=content.Rows;
                int count=Math.Min(VisibleLines,rows.Length-offset);
                if (rows.Length==0) Draw(g,"内容为空",normal,Muted,new Rectangle(pad,body.Top+pad,w-pad*2,P(26)));
                for (int i=0;i<count;i++)
                    Draw(g,rows[offset+i],normal,Ink,new Rectangle(pad,body.Top+P(9)+i*P(26),w-pad*2,P(26)));
                if (rows.Length>VisibleLines) {
                    status = String.Format("滚轮滚动    {0}–{1} / {2}",offset+1,offset+count,rows.Length);
                    int bh=Math.Max(P(18),body.Height*count/rows.Length);
                    using(var brush=new SolidBrush(Muted)) g.FillRectangle(brush,w-P(7),
                        body.Top+(body.Height-bh)*offset/(rows.Length-count),P(3),bh);
                }
            }
            Draw(g,"方向键切换文件      空格 / Esc 关闭",small,Muted,new Rectangle(pad,h-P(43),w-pad*2,P(42)));
            if (w>P(510)) Draw(g,status,small,Accent,new Rectangle(pad,h-P(43),w-pad*2,P(42)),true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) {
                version++;
                if (content!=null) content.Dispose();
                titleFont.Dispose(); normal.Dispose(); small.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
