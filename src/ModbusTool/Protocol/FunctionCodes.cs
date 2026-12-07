namespace ModbusTool.Protocol;

public static class FunctionCodes
{
    public const byte ReadHoldingRegisters = 0x03;
    public const byte ReadInputRegisters = 0x04;
    public const byte WriteSingleRegister = 0x06;
    public const byte WriteMultipleRegisters = 0x10;

    public static string Name(byte function) => function switch
    {
        ReadHoldingRegisters => "03 Read Holding Registers",
        ReadInputRegisters => "04 Read Input Registers",
        WriteSingleRegister => "06 Write Single Register",
        WriteMultipleRegisters => "16 Write Multiple Registers",
        _ => $"Unknown 0x{function:X2}"
    };
}

public static class ExceptionCodes
{
    public const byte IllegalFunction = 0x01;
    public const byte IllegalDataAddress = 0x02;
    public const byte IllegalDataValue = 0x03;
    public const byte SlaveDeviceFailure = 0x04;

    public static string Name(byte code) => code switch
    {
        IllegalFunction => "Illegal Function",
        IllegalDataAddress => "Illegal Data Address",
        IllegalDataValue => "Illegal Data Value",
        SlaveDeviceFailure => "Slave Device Failure",
        _ => $"Unknown exception 0x{code:X2}"
    };
}
