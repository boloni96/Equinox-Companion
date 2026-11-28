namespace EquinoxCompanion;

public sealed record QuestCheckpoint(string Revision,int Sequence,int NextStep,string Work)
{
    public bool Matches(string revision,int sequence,int stepCount,string work) =>
        Revision==revision && Sequence==sequence && Work==work && NextStep>0 && NextStep<stepCount;
}
