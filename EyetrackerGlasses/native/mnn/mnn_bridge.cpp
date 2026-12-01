#include <MNN/Interpreter.hpp>
#include <MNN/Tensor.hpp>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <memory>
#include <mutex>
#include <stdexcept>
#include <string>
#include <vector>

#ifdef _WIN32
#define API extern "C" __declspec(dllexport)
#else
#define API extern "C" __attribute__((visibility("default")))
#endif

namespace {
constexpr int max_rank = 8;
constexpr MNNForwardType preferred_backend =
#if defined(EYETRACKER_MNN_OPENCL)
    MNN_FORWARD_OPENCL;
#elif defined(EYETRACKER_MNN_COREML)
    MNN_FORWARD_NN;
#else
    MNN_FORWARD_CPU;
#endif
enum class ActiveBackend : int { Unknown = -1, Cpu, OpenCL, CoreML };
struct Output {
    std::string name;
    std::unique_ptr<MNN::Tensor> host;
};
struct Context {
    MNN::BackendConfig config;
    std::unique_ptr<MNN::Interpreter> net;
    MNN::Session* session = nullptr;
    MNN::Tensor* input = nullptr;
    std::unique_ptr<MNN::Tensor> host_input;
    std::vector<Output> outputs;
    int threads = 1;
    ActiveBackend backend = ActiveBackend::Unknown;
    std::mutex gate;
    ~Context() {
        outputs.clear();
        host_input.reset();
        if (net && session) net->releaseSession(session);
    }
};
void set_error(char* destination, size_t capacity, const char* text) noexcept {
    if (destination && capacity) std::snprintf(destination, capacity, "%s", text ? text : "MNN error");
}
// Work with unpacked host tensors. elementSize() on NC4HW4 includes padding.
int count(const MNN::Tensor& tensor) {
    auto type = tensor.getType();
    if (type.code != halide_type_float || type.bits != 32 || type.lanes != 1)
        throw std::runtime_error("Only FP32 input/output tensors are supported");
    const auto shape = tensor.shape();
    if (shape.size() > max_rank) throw std::runtime_error("Tensor rank exceeds bridge limit");
    size_t result = 1;
    for (int dim : shape) {
        if (dim <= 0 || result > static_cast<size_t>(INT32_MAX / sizeof(float)) / static_cast<size_t>(dim))
            throw std::runtime_error("Dynamic, empty or oversized tensor is not supported");
        result *= static_cast<size_t>(dim);
    }
    if (tensor.usize() != result * sizeof(float))
        throw std::runtime_error("Expected contiguous unpacked FP32 host tensor");
    return static_cast<int>(result);
}
std::unique_ptr<MNN::Tensor> host_tensor(MNN::Tensor* tensor) {
    const auto type = tensor->getType();
    if (type.code != halide_type_float || type.bits != 32 || type.lanes != 1)
        throw std::runtime_error("Only FP32 input/output tensors are supported");
    // getDimensionType maps NC4HW4 to CAFFE: the host copy removes channel padding.
    auto host = std::make_unique<MNN::Tensor>(tensor, tensor->getDimensionType());
    count(*host);
    if (!host->host<float>()) throw std::runtime_error("Could not allocate host tensor");
    return host;
}
void prepare_session(Context& ctx, MNNForwardType type) {
    MNN::ScheduleConfig config;
    config.numThread = type == MNN_FORWARD_OPENCL ? static_cast<int>(MNN_GPU_TUNING_FAST) : ctx.threads;
    config.type = type;
    config.backupType = MNN_FORWARD_CPU;
    config.backendConfig = &ctx.config;

    auto release = [&ctx](MNN::Session* session) { ctx.net->releaseSession(session); };
    std::unique_ptr<MNN::Session, decltype(release)> session(ctx.net->createSession(config), release);
    if (!session) throw std::runtime_error("MNN could not create session");
    int resize_status = -1;
    if (!ctx.net->getSessionInfo(session.get(), MNN::Interpreter::RESIZE_STATUS, &resize_status)
        || resize_status != 0)
        throw std::runtime_error("MNN could not prepare tensors for the session");
    int backend_types[2] = {-1, -1};
    if (!ctx.net->getSessionInfo(session.get(), MNN::Interpreter::BACKENDS, backend_types))
        throw std::runtime_error("MNN could not report the session backend");
    const int actual_backend = backend_types[0];
    if (actual_backend != type && !(type == MNN_FORWARD_CPU && actual_backend == MNN_FORWARD_CPU_EXTENSION))
        throw std::runtime_error("MNN could not activate the requested backend");

    const auto& inputs = ctx.net->getSessionInputAll(session.get());
    if (inputs.size() != 1) throw std::runtime_error("Expected exactly one model input");
    auto* input = inputs.begin()->second;
    if (!input || input->dimensions() < 1)
        throw std::runtime_error("Model has no valid input tensor");
    auto host = host_tensor(input);
    if (ctx.host_input && (host->getDimensionType() != ctx.host_input->getDimensionType()
        || host->shape() != ctx.host_input->shape()))
        throw std::runtime_error("Input layout changed when falling back to CPU");

    ctx.outputs.clear();
    ctx.host_input.reset();
    if (ctx.session) ctx.net->releaseSession(ctx.session);
    ctx.session = session.release();
    ctx.input = input;
    ctx.host_input = std::move(host);
    ctx.backend = type == MNN_FORWARD_OPENCL ? ActiveBackend::OpenCL
        : type == MNN_FORWARD_NN ? ActiveBackend::CoreML : ActiveBackend::Cpu;
}
void run_once(Context& ctx, const float* values, int length) {
    std::memcpy(ctx.host_input->host<float>(), values, static_cast<size_t>(length) * sizeof(float));
    if (!ctx.input->copyFromHostTensor(ctx.host_input.get())) throw std::runtime_error("Input copy failed");
    if (ctx.net->runSession(ctx.session) != MNN::NO_ERROR) throw std::runtime_error("MNN inference failed");
    std::vector<Output> outputs;
    for (const auto& item : ctx.net->getSessionOutputAll(ctx.session)) {
        if (!item.second) throw std::runtime_error("Null MNN output tensor");
        auto host = host_tensor(item.second);
        if (!item.second->copyToHostTensor(host.get())) throw std::runtime_error("Output copy failed");
        outputs.push_back({item.first, std::move(host)});
    }
    if (outputs.empty() || outputs.size() > 1024) throw std::runtime_error("Invalid number of MNN outputs");
    ctx.outputs = std::move(outputs);
}
int info(const MNN::Tensor& tensor, int* dimensions, int capacity, int* elements, int* nhwc) {
    const auto shape = tensor.shape();
    if (!dimensions || capacity < static_cast<int>(shape.size()) || !elements || !nhwc) return -1;
    *elements = count(tensor);
    *nhwc = tensor.getDimensionType() == MNN::Tensor::TENSORFLOW ? 1 : 0;
    for (size_t i = 0; i < shape.size(); ++i) dimensions[i] = shape[i];
    return static_cast<int>(shape.size());
}
}

API int mnn_bridge_abi_version() noexcept { return 2; }

API void* mnn_create(const uint8_t* model, size_t model_size, int threads, int backend,
    char* error, size_t error_capacity) noexcept {
    set_error(error, error_capacity, "");
    try {
        if (!model || !model_size || model_size > static_cast<size_t>(INT32_MAX)
            || threads < 1 || threads > 64 || (backend != 0 && backend != 1))
            throw std::runtime_error("Invalid model buffer, thread count or backend");
        auto ctx = std::make_unique<Context>();
        ctx->config.precision = MNN::BackendConfig::Precision_High;
        ctx->threads = threads;
        // MNN copies the buffer. Loading bytes also handles Unicode paths on Windows.
        ctx->net.reset(MNN::Interpreter::createFromBuffer(model, model_size));
        if (!ctx->net) throw std::runtime_error("MNN could not load model data");
        if (backend == 1 && preferred_backend != MNN_FORWARD_CPU) {
            try { prepare_session(*ctx, preferred_backend); }
            catch (const std::exception& accelerated_error) {
                try { prepare_session(*ctx, MNN_FORWARD_CPU); }
                catch (const std::exception& cpu_error) {
                    throw std::runtime_error(std::string(accelerated_error.what())
                        + "; CPU fallback: " + cpu_error.what());
                }
            }
        } else {
            prepare_session(*ctx, MNN_FORWARD_CPU);
        }
        return ctx.release();
    } catch (const std::exception& ex) { set_error(error, error_capacity, ex.what()); }
    catch (...) { set_error(error, error_capacity, "Native exception while creating MNN session"); }
    return nullptr;
}

API void mnn_destroy(void* handle) noexcept {
    // Managed SafeHandle prevents use-after-free; native callers must obey ownership.
    try { delete static_cast<Context*>(handle); } catch (...) { }
}
API int mnn_active_backend(void* handle) noexcept {
    try {
        auto* ctx = static_cast<Context*>(handle);
        if (!ctx) return -1;
        std::lock_guard<std::mutex> lock(ctx->gate);
        return static_cast<int>(ctx->backend);
    } catch (...) { return -1; }
}
API int mnn_input_info(void* handle, int* dimensions, int capacity, int* elements, int* nhwc) noexcept {
    try {
        auto* ctx = static_cast<Context*>(handle);
        if (!ctx) return -1;
        std::lock_guard<std::mutex> lock(ctx->gate);
        return info(*ctx->host_input, dimensions, capacity, elements, nhwc);
    } catch (...) { return -1; }
}
API int mnn_run(void* handle, const float* values, int length, char* error, size_t error_capacity) noexcept {
    set_error(error, error_capacity, "");
    try {
        auto* ctx = static_cast<Context*>(handle);
        if (!ctx || !values) throw std::runtime_error("Invalid input pointer or session");
        std::lock_guard<std::mutex> lock(ctx->gate);
        ctx->outputs.clear();
        if (length != count(*ctx->host_input)) throw std::runtime_error("Input length differs from model shape");
        try { run_once(*ctx, values, length); }
        catch (const std::exception& accelerated_error) {
            if (ctx->backend == ActiveBackend::Cpu) throw;
            try {
                prepare_session(*ctx, MNN_FORWARD_CPU);
                run_once(*ctx, values, length);
            } catch (const std::exception& cpu_error) {
                throw std::runtime_error(std::string(accelerated_error.what())
                    + "; CPU fallback: " + cpu_error.what());
            }
        }
        return 0;
    } catch (const std::exception& ex) { set_error(error, error_capacity, ex.what()); }
    catch (...) { set_error(error, error_capacity, "Native exception during MNN inference"); }
    return -1;
}
API int mnn_output_count(void* handle) noexcept {
    try {
        auto* ctx = static_cast<Context*>(handle);
        if (!ctx) return -1;
        std::lock_guard<std::mutex> lock(ctx->gate);
        return static_cast<int>(ctx->outputs.size());
    } catch (...) { return -1; }
}
API int mnn_output_info(void* handle, int index, int* dimensions, int capacity, int* elements,
    int* nhwc, char* name, size_t name_capacity) noexcept {
    try {
        auto* ctx = static_cast<Context*>(handle);
        if (!ctx) return -1;
        std::lock_guard<std::mutex> lock(ctx->gate);
        if (index < 0 || static_cast<size_t>(index) >= ctx->outputs.size()) return -1;
        const auto& output = ctx->outputs[index];
        set_error(name, name_capacity, output.name.c_str());
        return info(*output.host, dimensions, capacity, elements, nhwc);
    } catch (...) { return -1; }
}
API int mnn_output_copy(void* handle, int index, float* destination, int length) noexcept {
    try {
        auto* ctx = static_cast<Context*>(handle);
        if (!ctx || !destination) return -1;
        std::lock_guard<std::mutex> lock(ctx->gate);
        if (index < 0 || static_cast<size_t>(index) >= ctx->outputs.size()) return -1;
        const auto& host = *ctx->outputs[index].host;
        if (length != count(host)) return -1;
        std::memcpy(destination, host.host<float>(), static_cast<size_t>(length) * sizeof(float));
        return 0;
    } catch (...) { return -1; }
}
