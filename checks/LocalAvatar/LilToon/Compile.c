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

// Resolve staged aliases before preprocessing to avoid entry name collisions.
static void entry_names(char *source, char vertex[256], char fragment[256], char hull[256], char domain[256])
{
    static const char headers[] =
        "#include \"HLSLSupport.cginc\"\n"
        "#include \"UnityShaderVariables.cginc\"\n"
        "#include \"UnityShaderUtilities.cginc\"\n";
    char *line = strstr(source, headers);
    if (!line) return;
    line += sizeof headers - 1;
    while (!strncmp(line, "#define ", 8)) {
        char *end = strchr(line, '\n');
        if (!end) break;
        char *name = line + 8;
        size_t length = strspn(name, "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_");
        if (!length || length >= 256 || name[length] != ' ') break;
        char *value = name + length + 1;
        if (end - value == 4 || end - value == 6) {
            char *entry = end - value == 6 ? (!memcmp(value, "domain", 6) ? domain : NULL) :
                    !memcmp(value, "hull", 4) ? hull : !memcmp(value, "vert", 4) ? vertex : !memcmp(value, "frag", 4) ? fragment : NULL;
            if (entry) {
                memcpy(entry, name, length);
                entry[length] = 0;
                // Preserve line numbers and leave the staged source unchanged on disk.
                memset(line, ' ', end - line);
            }
        }
        line = end + 1;
    }
}

static int compile(int id, int stage, const char *entry, const void *text, UINT len)
{
    char path[64];
    static const char *entries[] = {"vert", "frag", "geom", "hull", "domain"};
    static const char *profiles[] = {"vs_5_0", "ps_5_0", "gs_5_0", "hs_5_0", "ds_5_0"};
    static const char *macros[] = {"SHADER_STAGE_VERTEX", "SHADER_STAGE_FRAGMENT", "SHADER_STAGE_GEOMETRY",
                                   "SHADER_STAGE_HULL", "SHADER_STAGE_DOMAIN"};
    snprintf(path, sizeof path, "%d.%s", id, entries[stage]);
    D3D_SHADER_MACRO defs[] = {{macros[stage], "1"}, {NULL, NULL}};
    ID3DBlob *code = NULL, *errors = NULL, *stripped = NULL;
    HRESULT hr = D3DCompile(text, len, path, defs, &includes, entry, profiles[stage],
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
    if (!out || !reflect(shader, out, stage == 0) || fclose(out)) return 0;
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

// One Wine process shares the compiler DLL. Each worker owns its blobs
// and files. The include handler is stateless and only reads staged inputs.
static int jobs[1024];
static LONG count;
static volatile LONG next_job, failed;

static DWORD WINAPI worker(void *unused)
{
    while (!InterlockedCompareExchange(&failed, 0, 0)) {
        LONG index = InterlockedIncrement(&next_job) - 1;
        if (index >= count) break;
        int id = jobs[index];
        const void *text;
        UINT len;
        char path[64];
        snprintf(path, sizeof path, "%d.hlsl", id);
        if (FAILED(read_file(path, &text, &len))) {
            InterlockedExchange(&failed, 1);
            break;
        }
        static const char marker[] = "// ULAC_GEOMETRY\n";
        int geometry = len >= sizeof marker - 1 && !memcmp(text, marker, sizeof marker - 1);
        char vertex[256] = "vert", fragment[256] = "frag";
        static const char tess_marker[] = "// ULAC_TESSELLATION\n";
        size_t offset = geometry ? sizeof marker - 1 : 0;
        int tess = len - offset >= sizeof tess_marker - 1 && !memcmp((const char *)text + offset, tess_marker, sizeof tess_marker - 1);
        char hull[256] = "hull", domain[256] = "domain";
        entry_names((char *)text, vertex, fragment, tess ? hull : NULL, tess ? domain : NULL);
        int ok = compile(id, 0, vertex, text, len) && compile(id, 1, fragment, text, len) &&
                 (!geometry || compile(id, 2, "geom", text, len)) &&
                 (!tess || (compile(id, 3, hull, text, len) && compile(id, 4, domain, text, len)));
        free((void *)text);
        if (!ok) {
            fprintf(stderr, "D3D11 compile or reflection failed on job %d.\n", id);
            InterlockedExchange(&failed, 1);
        }
    }
    return 0;
}

int main(int argc, char **argv)
{
    if (argc < 3 || argc > 1026) return 2;
    int threads = atoi(argv[1]);
    if (threads < 1 || threads > 64) return 2;
    count = argc - 2;
    int previous = -1;
    for (int i = 0; i < count; i++) {
        jobs[i] = atoi(argv[i+2]);
        if (jobs[i] <= previous || jobs[i] >= 1024) return 2;
        previous = jobs[i];
    }
    HANDLE handles[64];
    int started = 0;
    for (int i = 1; i < threads && i < count; i++) {
        HANDLE h = CreateThread(NULL, 0, worker, NULL, 0, NULL);
        if (!h) break;
        handles[started++] = h;
    }
    worker(NULL);
    for (int i = 0; i < started; i++) {
        WaitForSingleObject(handles[i], INFINITE);
        CloseHandle(handles[i]);
    }
    return failed ? 1 : 0;
}
