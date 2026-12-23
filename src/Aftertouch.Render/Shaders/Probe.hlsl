// How far off the scene is at a few places round one on the screen. DepthProbe. Run Compile.ps1 after editing.
cbuffer Probe : register(b0) {
    float2 Centre;      // pixels
    float Radius, Side; // ...round it, and how many places each way
    float2 Screen;      // pixels
    float2 Texels;      // scene depth texels to a pixel
};
Texture2D<float> SceneDepth : register(t0);
float4 ProbeVS(uint id : SV_VertexID) : SV_Position { return float4(float2(id == 1 ? 2 : 0, id == 2 ? 2 : 0) * float2(2, -2) + float2(-1, 1), 0, 1); }
float ProbePS(float4 pos : SV_Position) : SV_Target {
    float2 at = floor(Centre + (pos.xy / Side * 2 - 1) * Radius);
    if (any(at < 0) || any(at >= Screen)) return -1;
    return SceneDepth.Load(int3((at + .5) * Texels, 0));
}
