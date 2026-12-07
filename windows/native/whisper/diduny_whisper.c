// diduny_whisper: flat C shim over whisper.cpp v1.9.5 for P/Invoke (spec 10 §9.2).
// C# never marshals whisper_full_params by value: its layout changes between versions.
// Port of: WhisperContext (Diduny/Core/Whisper/WhisperContext.swift) and the VAD calls of
// SilenceAutoStopMonitor (Diduny/Core/Services/SilenceAutoStopMonitor.swift).

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdlib.h>

#include "whisper.h"
#include "ggml-backend.h"

#define DW_API __declspec(dllexport)

typedef void (*dw_progress_cb)(int progress, void *user);
typedef int (*dw_abort_cb)(void *user);

// ggml loads its CPU backend variants (GGML_BACKEND_DL) from a folder. The default is the
// folder of the exe, which is wrong for a test host; use the folder of this dll.
static INIT_ONCE g_backends_once = INIT_ONCE_STATIC_INIT;

static BOOL CALLBACK dw_load_backends(PINIT_ONCE once, PVOID param, PVOID *ctx) {
    (void)once; (void)param; (void)ctx;
    HMODULE self = NULL;
    wchar_t wide[MAX_PATH * 4];
    char utf8[MAX_PATH * 12];
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                            (LPCWSTR)&dw_load_backends, &self)) {
        ggml_backend_load_all();
        return TRUE;
    }
    DWORD n = GetModuleFileNameW(self, wide, (DWORD)(sizeof(wide) / sizeof(wide[0])));
    while (n > 0 && wide[n - 1] != L'\\' && wide[n - 1] != L'/') n--;
    wide[n] = 0;
    if (n == 0 || WideCharToMultiByte(CP_UTF8, 0, wide, -1, utf8, (int)sizeof(utf8), NULL, NULL) == 0) {
        ggml_backend_load_all();
        return TRUE;
    }
    ggml_backend_load_all_from_path(utf8);
    return TRUE;
}

static void dw_ensure_backends(void) {
    InitOnceExecuteOnce(&g_backends_once, dw_load_backends, NULL, NULL);
}

// whisper.cpp opens a narrow path with the ANSI code page, which breaks a Cyrillic user
// folder. Read the file through _wfopen and a model loader instead.
typedef struct { FILE *file; } dw_file;

static size_t dw_read(void *ctx, void *output, size_t size) {
    dw_file *f = (dw_file *)ctx;
    return f->file ? fread(output, 1, size, f->file) : 0;
}

static bool dw_eof(void *ctx) {
    dw_file *f = (dw_file *)ctx;
    return f->file == NULL || feof(f->file) != 0;
}

static void dw_close(void *ctx) {
    dw_file *f = (dw_file *)ctx;
    if (f->file) {
        fclose(f->file);
        f->file = NULL;
    }
}

static int dw_open(const wchar_t *path, dw_file *f, whisper_model_loader *loader) {
    f->file = _wfopen(path, L"rb");
    if (!f->file) return 0;
    loader->context = f;
    loader->read = dw_read;
    loader->eof = dw_eof;
    loader->close = dw_close;
    return 1;
}

DW_API struct whisper_context *dw_init(const wchar_t *path, int use_gpu) {
    dw_ensure_backends();
    dw_file f;
    whisper_model_loader loader;
    if (!path || !dw_open(path, &f, &loader)) return NULL;
    struct whisper_context_params params = whisper_context_default_params();
    params.use_gpu = use_gpu != 0;
    struct whisper_context *ctx = whisper_init_with_params(&loader, params);
    dw_close(&f);
    return ctx;
}

DW_API void dw_free(struct whisper_context *ctx) {
    if (ctx) whisper_free(ctx);
}

typedef struct {
    dw_progress_cb progress;
    dw_abort_cb abort;
    void *user;
} dw_callbacks;

static void dw_on_progress(struct whisper_context *ctx, struct whisper_state *state, int progress, void *user) {
    (void)ctx; (void)state;
    dw_callbacks *cb = (dw_callbacks *)user;
    if (cb->progress) cb->progress(progress, cb->user);
}

static bool dw_on_abort(void *user) {
    dw_callbacks *cb = (dw_callbacks *)user;
    return cb->abort && cb->abort(cb->user) != 0;
}

// Greedy sampling, timestamps on, many segments (Mac WhisperContext.run). Returns whisper_full's code.
DW_API int dw_transcribe(struct whisper_context *ctx, const float *samples, int n, const char *lang_or_null,
                         int translate, const char *prompt_or_null, int threads, dw_progress_cb progress,
                         dw_abort_cb abort, void *user) {
    if (!ctx) return -1;
    struct whisper_full_params params = whisper_full_default_params(WHISPER_SAMPLING_GREEDY);
    dw_callbacks cb = {progress, abort, user};
    params.n_threads = threads > 0 ? threads : 1;
    params.print_realtime = false;
    params.print_progress = false;
    params.print_timestamps = false;
    params.print_special = false;
    params.no_timestamps = false;
    params.single_segment = false;
    params.translate = translate != 0;
    params.language = lang_or_null ? lang_or_null : "auto";
    params.initial_prompt = prompt_or_null;
    params.progress_callback = dw_on_progress;
    params.progress_callback_user_data = &cb;
    params.abort_callback = dw_on_abort;
    params.abort_callback_user_data = &cb;
    return whisper_full(ctx, params, samples, n);
}

DW_API int dw_segment_count(struct whisper_context *ctx) {
    return ctx ? whisper_full_n_segments(ctx) : 0;
}

DW_API const char *dw_segment_text(struct whisper_context *ctx, int i) {
    return ctx ? whisper_full_get_segment_text(ctx, i) : NULL;
}

DW_API long long dw_segment_t0(struct whisper_context *ctx, int i) {
    return ctx ? whisper_full_get_segment_t0(ctx, i) : 0;
}

DW_API long long dw_segment_t1(struct whisper_context *ctx, int i) {
    return ctx ? whisper_full_get_segment_t1(ctx, i) : 0;
}

DW_API int dw_is_multilingual(struct whisper_context *ctx) {
    return ctx ? whisper_is_multilingual(ctx) : 0;
}

// Silero VAD: 1 thread, no GPU (Mac SilenceAutoStopMonitor).
DW_API struct whisper_vad_context *dw_vad_init(const wchar_t *path) {
    dw_ensure_backends();
    dw_file f;
    whisper_model_loader loader;
    if (!path || !dw_open(path, &f, &loader)) return NULL;
    struct whisper_vad_context_params params = whisper_vad_default_context_params();
    params.n_threads = 1;
    params.use_gpu = false;
    struct whisper_vad_context *vad = whisper_vad_init_with_params(&loader, params);
    dw_close(&f);
    // whisper_vad_init_context allocates the LSTM h/c state and never clears it, and
    // whisper_vad_detect_speech_no_reset starts from it. A fresh process gets zeroed pages; a
    // context made after another one was freed reuses that heap block and its stale values,
    // which saturate the LSTM: one constant probability (~0.35) for every frame, never speech.
    if (vad) whisper_vad_reset_state(vad);
    return vad;
}

// Keeps the LSTM state between calls (streaming). Returns 1 on success.
DW_API int dw_vad_detect(struct whisper_vad_context *vad, const float *samples, int n) {
    return vad && whisper_vad_detect_speech_no_reset(vad, samples, n) ? 1 : 0;
}

DW_API int dw_vad_n_probs(struct whisper_vad_context *vad) {
    return vad ? whisper_vad_n_probs(vad) : 0;
}

DW_API const float *dw_vad_probs(struct whisper_vad_context *vad) {
    return vad ? whisper_vad_probs(vad) : NULL;
}

DW_API void dw_vad_free(struct whisper_vad_context *vad) {
    if (vad) whisper_vad_free(vad);
}
