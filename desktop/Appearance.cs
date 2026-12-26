using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;

internal static class Appearance {
    public static bool Dark {
        get {
            try {return File.ReadAllText(Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA"),"DriveMount","theme.txt")).Trim()=="dark";}
            catch {return false;}
        }
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h,int attr,ref int value,int size);
    public static void Paint(Form form){
        bool dark=Dark;
        int n=dark?1:0;
        DwmSetWindowAttribute(form.Handle,20,ref n,4);
        form.BackColor=dark?Color.FromArgb(17,25,36):Color.FromArgb(244,246,250);
        form.ForeColor=dark?Color.FromArgb(237,244,251):Color.FromArgb(25,38,56);
        foreach(Control item in form.Controls){
            item.BackColor=form.BackColor;
            item.ForeColor=form.ForeColor;
            var button=item as Button;
            if(button==null)continue;
            button.FlatStyle=FlatStyle.Flat;
            button.FlatAppearance.BorderSize=0;
            button.BackColor=dark?Color.FromArgb(38,54,75):Color.FromArgb(228,235,243);
            if(button.DialogResult==DialogResult.Yes){
                button.BackColor=Color.FromArgb(0,119,104);
                button.ForeColor=Color.White;
            }
        }
    }
    public static bool Ask(string text,string title="Drive Mount",bool confirm=false){
        using(var form=new Form()){
            form.Text=title;form.ShowIcon=false;form.ShowInTaskbar=false;
            form.FormBorderStyle=FormBorderStyle.FixedDialog;
            form.MinimizeBox=form.MaximizeBox=false;
            form.StartPosition=FormStartPosition.CenterScreen;
            form.Font=new Font("Segoe UI",10);
            form.AutoScaleMode=AutoScaleMode.Dpi;
            var label=new Label{Text=text,AutoSize=true,MaximumSize=new Size(398,0),Location=new Point(20,18)};
            form.Controls.Add(label);
            int y=label.Bottom+20;
            form.ClientSize=new Size(440,y+55);
            var cancel=new Button{Text=confirm?"Отмена":"Закрыть",DialogResult=DialogResult.Cancel,Bounds=new Rectangle(confirm?164:298,y,122,36)};
            form.Controls.Add(cancel);
            form.CancelButton=cancel;form.AcceptButton=cancel;
            if(confirm)form.Controls.Add(new Button{Text="Подтвердить",DialogResult=DialogResult.Yes,Bounds=new Rectangle(298,y,122,36)});
            Paint(form);
            return form.ShowDialog()==DialogResult.Yes;
        }
    }
    class MenuColors:ProfessionalColorTable {
        public override Color ToolStripDropDownBackground {get{return Color.FromArgb(28,40,57);}}
        public override Color MenuItemSelected {get{return Color.FromArgb(40,70,80);}}
        public override Color MenuItemBorder {get{return MenuItemSelected;}}
        public override Color MenuBorder {get{return Color.FromArgb(53,72,95);}}
        public override Color SeparatorDark {get{return MenuBorder;}}
        public override Color SeparatorLight {get{return MenuBorder;}}
    }
    public static void StyleMenu(ContextMenuStrip menu){
        bool dark=Dark;
        menu.ShowImageMargin=false;
        menu.Renderer=dark?new ToolStripProfessionalRenderer(new MenuColors()):new ToolStripProfessionalRenderer();
        menu.BackColor=dark?Color.FromArgb(28,40,57):Color.White;
        foreach(ToolStripItem item in menu.Items)item.ForeColor=dark?Color.White:Color.FromArgb(25,38,56);
    }
}
