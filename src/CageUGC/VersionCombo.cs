namespace CageUGC;

// WPF input timestamps use signed, wrapping milliseconds. Count the first click
// of the next streak immediately, irrespective of Windows double-click settings.
internal sealed class VersionCombo
{
    private int last,count;
    internal bool Click(int timestamp)
    {
        count=count!=0&&unchecked((uint)(timestamp-last))<=500 ? count+1 : 1;
        last=timestamp;
        if(count<5)return false;
        count=0;
        return true;
    }
}
