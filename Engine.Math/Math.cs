namespace Engine.Math;

public static class Math
{
    public static int Max(int a, int b) => a > b ? a : b;
    public static uint Max(uint a, uint b) => a > b ? a : b;
    public static float Max(float a, float b) => a > b ? a : b;
    public static double Max(double a, double b) => a > b ? a : b;

    public static int Min(int a, int b) => a < b ? a : b;
    public static uint Min(uint a, uint b) => a < b ? a : b;
    public static float Min(float a, float b) => a < b ? a : b;
    public static double Min(double a, double b) => a < b ? a : b;
}
