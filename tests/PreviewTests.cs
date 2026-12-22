using System;
using System.IO;
using System.Drawing;
using System.Text;
using System.Linq;
using System.IO.Compression;
using DeskOrganizer;
class Tests {
 static void Test(string path, Func<PreviewData,bool> check, int page=0) {
   using (var data = PreviewData.Load(Path.GetFullPath(path),page)) {
      bool ok=check(data);
      Console.WriteLine((ok?"PASS ":"FAIL ")+Path.GetFileName(path)+" "+data.Detail);
      if(!ok) Environment.ExitCode=1;
      if (File.Exists(path)) using (File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {}
   }
 }
 static void Main() {
   using(var bmp = new Bitmap(510,280)) bmp.Save("image.png",System.Drawing.Imaging.ImageFormat.Png);
   Test("image.png",d=>d.Image!=null&&d.Image.Width==510);
   Test("text.txt",d=>d.Rows[0]=="快速预览");
   Test("中文.txt",d=>d.Rows[0]=="中文");
   Test("sample.docx",d=>d.Rows[0]=="采购明细");
   Test("sample.xlsx",d=>d.Rows[0].Contains("库存")&&d.Rows[0].Contains("123"));
   Test("sample.pptx",d=>d.Rows[1]=="月报");
   Test("sample.zip",d=>d.Rows.Length==2);
   Test("sample.pdf",d=>d.Image!=null&&d.Pages==2);
   Test("sample.pdf",d=>d.Image!=null&&d.Pages==2,1);
   Test("invalid.pdf",d=>d.Detail=="无法预览");
   Test("missing.txt",d=>d.Detail=="文件不存在");
   Test("unknown.fake",d=>d.Rows[0]=="文件信息");
   Test(".",d=>d.Rows.Length>4);
 }
}