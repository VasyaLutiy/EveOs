using System;
using System.Drawing;
class Pixels {
 static void Main(string[] args){
 foreach(string file in args)using(var b=new Bitmap(file)){
 int x0=b.Width==740?220:b.Width==510?-5:0;
 int y0=b.Width==740?327:37;
 Console.WriteLine(file);
 foreach(int y in new[]{y0,y0+19}){
 foreach(int col in new[]{30,365}){
 for(int x=col;x<col+65;x++){
 int max=0;for(int j=-6;j<=6;j++)max=Math.Max(max,b.GetPixel(x+x0,y+j).R);
 if(max>85)Console.Write(x+" ");
 }
 Console.WriteLine();
 }
 }
 }
 }
}
