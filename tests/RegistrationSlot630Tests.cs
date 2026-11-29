using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class RegistrationSlot630Tests
{
    [ModuleInitializer]
    internal static void Run(){
        var state=new SelectedRegistrationAccount();
        var scope=new string('a',64);
        state.Observe(scope,1);
        state.Observe(scope,-1);
        if(state.Slot(scope)!=1)throw new Exception("Login transition lost selected slot");
        state.Clear();
        if(state.Slot(scope)!=-1)throw new Exception("Old slot survived account picker");
        state.Observe(scope,0);
        if(state.Slot(scope)!=0 || state.Slot(new string('b',64))!=-1)
            throw new Exception("Changed service account or pairing was not respected");
    }
}
