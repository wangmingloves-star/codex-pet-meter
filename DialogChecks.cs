using System;
using System.Reflection;
using System.Windows.Forms;

internal static class DialogChecks
{
    static void Require(bool ok,string step)
    {
        if(!ok) throw new InvalidOperationException("Account dialog: "+step);
    }
    static object InvokeForm(AccountDialog form,string name,object arg)
    {
        return typeof(Form).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Instance,null,new[]{arg is Keys ? typeof(Keys) : typeof(EventArgs)},null).Invoke(form,new object[]{arg});
    }
    static void Trial(AccountBook book,string name,Action<AccountDialog> action,DialogResult expected)
    {
        using(var dialog=new AccountDialog(book))
        using(var timeout=new Timer())
        {
            bool expired=false,ran=false;
            Exception failure=null;
            timeout.Interval=3500;
            timeout.Tick+=delegate{expired=true;dialog.Close();};
            dialog.Shown+=delegate{
                dialog.BeginInvoke((Action)delegate{
                    try{ran=true;action(dialog);}
                    catch(Exception ex){failure=ex;dialog.Close();}
                });
            };
            timeout.Start();
            var result=dialog.ShowDialog();
            timeout.Stop();
            if(failure!=null) throw new InvalidOperationException(name,failure);
            Require(ran && !expired && !dialog.Visible && result==expected && ((dialog.SavedSlot!=null)==(expected==DialogResult.OK)),name);
        }
    }
    internal static int Run(AccountBook testBook)
    {
        int before=testBook.Read().Count;
        Trial(testBook,"Deactivate",delegate(AccountDialog d){InvokeForm(d,"OnDeactivate",EventArgs.Empty);},DialogResult.Cancel);
        using(var other=new Form())
            Trial(testBook,"Focus another window",delegate(AccountDialog d){other.Show();other.Activate();},DialogResult.Cancel);
        Trial(testBook,"Esc",delegate(AccountDialog d){Require((bool)InvokeForm(d,"ProcessDialogKey",Keys.Escape),"Esc handled");},DialogResult.Cancel);
        Trial(testBook,"X",delegate(AccountDialog d){d.Close();},DialogResult.Cancel);
        Trial(testBook,"Cancel",delegate(AccountDialog d){d.CancelButton.PerformClick();},DialogResult.Cancel);
        Trial(testBook,"Validation and lost activation",delegate(AccountDialog d){
            d.AcceptButton.PerformClick();
            Require(d.DialogResult==DialogResult.None && d.SavedSlot==null,"invalid name stays open");
            foreach(Control c in d.Controls) if(c is TextBox) c.Text="中文昵称";
            ((Control)d.CancelButton).Focus();
            Require(d.DialogResult==DialogResult.None,"internal focus stays open");
            InvokeForm(d,"OnDeactivate",EventArgs.Empty);
        },DialogResult.Cancel);
        Trial(testBook,"Committed result",delegate(AccountDialog d){
            d.SavedSlot=AccountSlot.Primary;d.DialogResult=DialogResult.OK;
            InvokeForm(d,"OnDeactivate",EventArgs.Empty);
        },DialogResult.OK);
        Require(before==testBook.Read().Count,"cancel leaves profiles unchanged");
        Console.WriteLine("Dialog modal checks OK: focus another window, deactivation, Esc, X, Cancel, validation and completed result");
        return 8;
    }
}
