// The extension methods replace the engine calls that take managed lists and arrays, which IL2CPP does not have.
// Global, so the sources shared with the Unity fixture projects compile unchanged on both sides.
global using Rupture.Interop;
