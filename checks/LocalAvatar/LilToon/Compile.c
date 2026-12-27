// SPDX-License-Identifier: AGPL-3.0-or-later
// Compile a directory of independent HLSL jobs using the public D3DCompiler API.
// Only generated jobs and the staged lilToon includes are visible to #include.
#define COBJMACROS
#include <windows.h>
#include <d3dcompiler.h>
#include <d3d11shader.h>
#include <stdio.h>
#include <string.h>

static HRESULT read_file(const char *path, const void **data, UINT *len)
{
    FILE *f = fopen(path, "rb");
    if (!f) return E_FAIL;
    if (fseek(f, 0, SEEK_END)) { fclose(f); return E_FAIL; }
    long size = ftell(f);
    rewind(f);
    if (size < 0 || size > (8 << 20)) { fclose(f); return E_FAIL; }
    char *s = malloc((size_t)size + 1);
    if (!s || fread(s, 1, size, f) != (size_t)size) {
        free(s);
        fclose(f);
        return E_FAIL;
    }
    fclose(f);
    s[size] = 0;
    *data = s;
    *len = (UINT)size;
    return S_OK;
}

static HRESULT WINAPI include_file(ID3DInclude *self, D3D_INCLUDE_TYPE type, LPCSTR name,
                                   LPCVOID parent, LPCVOID *data, UINT *len)
{
    if (!strncmp(name, "Includes/", 9)) name += 9;
    if (!strcmp(name, "VRC Light Volumes/LightVolumes.cginc")) return read_file(name, data, len);
    if (!strcmp(name, "LightVolumesBuildConfig.cginc"))
        return read_file("VRC Light Volumes/LightVolumesBuildConfig.cginc", data, len);
    if (strpbrk(name, "/\\:") || strstr(name, "..")) return E_FAIL;
    if (strncmp(name, "lil_", 4) && strcmp(name, "openlit_core.hlsl")) {
        char path[256];
        if (strlen(name) > 200) return E_FAIL;
        snprintf(path, sizeof path, "Shaders/CGIncludes/%s", name);
        return read_file(path, data, len);
    }
    return read_file(name, data, len);
}

static HRESULT WINAPI close_file(ID3DInclude *self, LPCVOID data)
{
    free((void *)data);
    return S_OK;
}

static ID3DIncludeVtbl methods = {include_file, close_file};
static ID3DInclude includes = {&methods};

static int reflect(ID3D11ShaderReflection *s, FILE *out, int vertex)
{
    D3D11_SHADER_DESC desc;
    if (FAILED(s->lpVtbl->GetDesc(s, &desc))) return 0;
    for (UINT i = 0; vertex && i < desc.InputParameters; ++i) {
        D3D11_SIGNATURE_PARAMETER_DESC p;
        if (FAILED(s->lpVtbl->GetInputParameterDesc(s, i, &p))) return 0;
        if (p.SystemValueType == D3D_NAME_UNDEFINED && p.ReadWriteMask)
            fprintf(out, "input %s %u\n", p.SemanticName, p.SemanticIndex);
    }
    for (UINT i = 0; i < desc.BoundResources; ++i) {
        D3D11_SHADER_INPUT_BIND_DESC b;
        if (FAILED(s->lpVtbl->GetResourceBindingDesc(s, i, &b)) || b.BindCount != 1) return 0;
        if (b.Type == D3D_SIT_SAMPLER) fprintf(out, "sampler %s %u\n", b.Name, b.BindPoint);
        else if (b.Type == D3D_SIT_TEXTURE) fprintf(out, "texture %s %u %u\n", b.Name, b.BindPoint, b.Dimension);
        else if (b.Type == D3D_SIT_CBUFFER) {
            ID3D11ShaderReflectionConstantBuffer *buffer = s->lpVtbl->GetConstantBufferByName(s, b.Name);
            D3D11_SHADER_BUFFER_DESC cb;
            if (FAILED(buffer->lpVtbl->GetDesc(buffer, &cb))) return 0;
            fprintf(out, "buffer %s %u %u\n", b.Name, b.BindPoint, cb.Size);
            for (UINT j = 0; j < cb.Variables; ++j) {
                ID3D11ShaderReflectionVariable *var = buffer->lpVtbl->GetVariableByIndex(buffer, j);
                D3D11_SHADER_VARIABLE_DESC v;
                if (FAILED(var->lpVtbl->GetDesc(var, &v))) return 0;
                if (!(v.uFlags & D3D_SVF_USED)) continue;
                ID3D11ShaderReflectionType *type = var->lpVtbl->GetType(var);
                D3D11_SHADER_TYPE_DESC t;
                if (FAILED(type->lpVtbl->GetDesc(type, &t)) || t.Members) return 0;
                fprintf(out, "constant %s %u %u %u %u %u %u\n", v.Name, v.StartOffset,
                    t.Elements, t.Type, t.Rows, t.Columns, t.Class);
            }
        } else return 0;
    }
    return !ferror(out);
}

static int compile(int id, int vertex, const void *text, UINT len)
{
    char path[64];
    const char *entry = vertex ? "vert" : "frag";
    snprintf(path, sizeof path, "%d.%s", id, entry);
    D3D_SHADER_MACRO defs[] = {{vertex ? "SHADER_STAGE_VERTEX" : "SHADER_STAGE_FRAGMENT", "1"}, {NULL, NULL}};
    ID3DBlob *code = NULL, *errors = NULL, *stripped = NULL;
    HRESULT hr = D3DCompile(text, len, path, defs, &includes, entry, vertex ? "vs_5_0" : "ps_5_0",
        D3DCOMPILE_ENABLE_BACKWARDS_COMPATIBILITY | D3DCOMPILE_PACK_MATRIX_COLUMN_MAJOR | D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &errors);
    if (errors) {
        if (FAILED(hr)) fwrite(ID3D10Blob_GetBufferPointer(errors), 1, ID3D10Blob_GetBufferSize(errors), stderr);
        ID3D10Blob_Release(errors);
    }
    if (FAILED(hr)) return 0;
    const void *bytes = ID3D10Blob_GetBufferPointer(code);
    SIZE_T size = ID3D10Blob_GetBufferSize(code);
    ID3D11ShaderReflection *shader = NULL;
    if (FAILED(D3DReflect(bytes, size, &IID_ID3D11ShaderReflection, (void **)&shader))) return 0;
    FILE *out = fopen(path, "wb");
    if (!out || !reflect(shader, out, vertex) || fclose(out)) return 0;
    shader->lpVtbl->Release(shader);
    if (FAILED(D3DStripShader(bytes, size, D3DCOMPILER_STRIP_REFLECTION_DATA | D3DCOMPILER_STRIP_DEBUG_INFO, &stripped))) return 0;
    strcat(path, ".dxbc");
    out = fopen(path, "wb");
    size = ID3D10Blob_GetBufferSize(stripped);
    if (!out || fwrite(ID3D10Blob_GetBufferPointer(stripped), 1, size, out) != size || fclose(out)) return 0;
    ID3D10Blob_Release(stripped);
    ID3D10Blob_Release(code);
    return 1;
}

int main(int argc, char **argv)
{
    if (argc != 2) return 2;
    int count = atoi(argv[1]);
    if (count < 1 || count > 1024) return 2;
    for (int i = 0; i < count; ++i) {
        const void *text;
        UINT len;
        char path[64];
        snprintf(path, sizeof path, "%d.hlsl", i);
        if (FAILED(read_file(path, &text, &len))) return 1;
        if (!compile(i, 1, text, len) || !compile(i, 0, text, len)) {
            fprintf(stderr, "D3D11 compile or reflection failed on job %d.\n", i);
            return 1;
        }
        free((void *)text);
    }
    return 0;
}
