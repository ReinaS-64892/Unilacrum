// SPDX-License-Identifier: AGPL-3.0-or-later
// Compile only the sample's own HLSL in an isolated Wine prefix.
// Validate the public D3D11 binding information against AvatarShaderWriter.
#define COBJMACROS
#include <stdio.h>
#include <string.h>
#include <windows.h>
#include <d3dcompiler.h>
#include <d3d11shader.h>

static int binding(ID3D11ShaderReflection *shader, const char *name, D3D_SHADER_INPUT_TYPE kind)
{
    D3D11_SHADER_INPUT_BIND_DESC b;
    return SUCCEEDED(shader->lpVtbl->GetResourceBindingDescByName(shader, name, &b))
        && b.Type == kind && b.BindPoint == 0 && b.BindCount == 1;
}

static int layout(ID3D11ShaderReflection *shader, int vertex)
{
    D3D11_SHADER_DESC info;
    if (FAILED(shader->lpVtbl->GetDesc(shader, &info)) || info.ConstantBuffers != 1 ||
        info.BoundResources != (vertex ? 1u : 3u) || !binding(shader, "$Globals", D3D_SIT_CBUFFER))
        return 0;
    if (!vertex && (!binding(shader, "_MainTex", D3D_SIT_TEXTURE) ||
        !binding(shader, "sampler_MainTex", D3D_SIT_SAMPLER))) return 0;
    ID3D11ShaderReflectionConstantBuffer *buffer = shader->lpVtbl->GetConstantBufferByIndex(shader, 0);
    D3D11_SHADER_BUFFER_DESC cb;
    if (FAILED(buffer->lpVtbl->GetDesc(buffer, &cb)) || cb.Size != 160 || cb.Variables != 4) return 0;
    const char *names[] = { "unity_ObjectToWorld", "unity_MatrixVP", "_Color", "_MainTex_ST" };
    const unsigned offsets[] = { 0, 64, 128, 144, 160 };
    for (unsigned i = 0; i < 4; ++i) {
        ID3D11ShaderReflectionVariable *var = buffer->lpVtbl->GetVariableByIndex(buffer, i);
        D3D11_SHADER_VARIABLE_DESC v;
        if (FAILED(var->lpVtbl->GetDesc(var, &v)) || strcmp(v.Name, names[i]) ||
            v.StartOffset != offsets[i] || v.Size != offsets[i+1] - offsets[i] ||
            !!(v.uFlags & D3D_SVF_USED) != (vertex ? i != 2 : i == 2)) return 0;
    }
    return 1;
}

static int compile(const char *text, size_t size, int vertex)
{
    const char *entry = vertex ? "AvatarPosition" : "AvatarColor";
    ID3DBlob *code = NULL, *errors = NULL;
    HRESULT result = D3DCompile(text, size, "AvatarDiffuse.hlsl", NULL, NULL, entry,
        vertex ? "vs_4_0" : "ps_4_0", D3DCOMPILE_ENABLE_STRICTNESS |
        D3DCOMPILE_PACK_MATRIX_COLUMN_MAJOR | D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &errors);
    if (errors) {
        fwrite(ID3D10Blob_GetBufferPointer(errors), 1, ID3D10Blob_GetBufferSize(errors), stderr);
        ID3D10Blob_Release(errors);
    }
    if (FAILED(result)) return 1;
    const void *bytes = ID3D10Blob_GetBufferPointer(code);
    size_t length = ID3D10Blob_GetBufferSize(code);
    ID3D11ShaderReflection *shader = NULL;
    if (FAILED(D3DReflect(bytes, length, &IID_ID3D11ShaderReflection, (void **)&shader)) ||
        !layout(shader, vertex)) {
        fprintf(stderr, "Unexpected D3D11 bindings for %s.\n", entry);
        return 1;
    }
    shader->lpVtbl->Release(shader);
    FILE *output = fopen(vertex ? "vertex.dxbc" : "fragment.dxbc", "wb");
    if (!output || fwrite(bytes, 1, length, output) != length || fclose(output)) return 1;
    ID3D10Blob_Release(code);
    return 0;
}

int main(void)
{
    char text[65536];
    FILE *input = fopen("AvatarDiffuse.hlsl", "rb");
    if (!input) return 1;
    size_t size = fread(text, 1, sizeof(text), input);
    int valid = size && !ferror(input) && feof(input);
    fclose(input);
    return !valid || compile(text, size, 1) || compile(text, size, 0);
}
