namespace EyetrackerGlasses.Mnn;

/// <summary>Primary session backend. Individual operations can run on the CPU.</summary>
public enum MnnBackend
{
    Unknown = -1,
    Cpu = 0,
    OpenCL = 1,
    CoreML = 2
}
