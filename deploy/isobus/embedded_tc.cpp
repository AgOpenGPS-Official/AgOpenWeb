// In-process adapter for AOG-TaskController. All calls run on the VT stack thread.
#include "isoshim.h"
#include "task_controller.hpp"
#include "settings.hpp"
#include "isobus/isobus/can_network_manager.hpp"
#include "isobus/isobus/isobus_functionalities.hpp"
#include "isobus/isobus/isobus_speed_distance_messages.hpp"
#include <algorithm>
#include <chrono>
#include <filesystem>
#include <memory>

// The standalone server also saves diagnostic copies. Keep them separate from
// the standalone profile cache. The application receives the active pool in memory.
static std::filesystem::path cacheDirectory;
std::string Settings::get_filename_path(std::string relative) {
    auto path = cacheDirectory / relative;
    std::error_code error;
    std::filesystem::create_directories(path.parent_path(), error);
    return path.string();
}

namespace {
using namespace isobus;
using Clock = std::chrono::steady_clock;
using CF = std::shared_ptr<ControlFunction>;
class EmbeddedServer final : public MyTCServer {
public:
    using MyTCServer::MyTCServer;
    std::uint32_t revision = 0;
    bool activate_object_pool(CF cf, ObjectPoolActivationError &error, ObjectPoolErrorCodes &code,
                              std::uint16_t &parent, std::uint16_t &object) override {
        if (!MyTCServer::activate_object_pool(cf, error, code, parent, object)) return false;
        ++revision;
        return true;
    }
};
std::shared_ptr<InternalControlFunction> tc, tractor;
std::unique_ptr<EmbeddedServer> server;
std::unique_ptr<ControlFunctionFunctionalities> capabilities;
std::unique_ptr<SpeedMessagesInterface> speed;
std::uint64_t lastName = 0;
std::uint32_t lastRevision = 0;
bool armed = false;
Clock::time_point nextPoll;
}

extern "C" ISOSHIM_API int isoshim_tc_start(const char *directory, const char *language) {
    if (server) return 0;
    cacheDirectory = std::filesystem::u8path(directory);
    auto &network = CANNetworkManager::CANNetwork;
    tc = network.create_internal_control_function(NAME(0xA0008200AFE00014ULL), 0, 247);
    tractor = network.create_internal_control_function(NAME(0x20008600AFE00014ULL), 0, 240);
    if (!tc || !tractor) return 0;
    server = std::make_unique<EmbeddedServer>(tc, TaskControllerServer::TaskControllerVersion::SecondPublishedEdition);
    server->get_language_command_interface().set_language_code(language);
    server->initialize();
    server->set_task_totals_active(true);
    capabilities = std::make_unique<ControlFunctionFunctionalities>(tc);
    using Features = ControlFunctionFunctionalities::Functionalities;
    capabilities->set_functionality_is_supported(Features::TaskControllerBasicServer, 1, true);
    capabilities->set_functionality_is_supported(Features::TaskControllerSectionControlServer, 1, true);
    capabilities->set_task_controller_section_control_server_option_state(1, 64);
    speed = std::make_unique<SpeedMessagesInterface>(tractor, true, true, true, false);
    speed->initialize();
    speed->machineSelectedSpeedTransmitData.set_speed_source(MachineSelectedSpeedData::SpeedSource::NavigationBasedSpeed);
    lastName = 0;
    lastRevision = 0;
    armed = false;
    nextPoll = {};
    return 1;
}

extern "C" ISOSHIM_API void isoshim_tc_stop() {
    if (server && armed) {
        std::vector<bool> off(64, false);
        server->update_section_states(off);
        server->update_section_control_enabled(false);
        armed = false;
        isoshim_step();
    }
    speed.reset();
    capabilities.reset();
    if (server) server->terminate();
    server.reset();
    auto &network = CANNetworkManager::CANNetwork;
    if (tc) network.deactivate_control_function(tc);
    if (tractor) network.deactivate_control_function(tractor);
    tc.reset();
    tractor.reset();
}

// Returns -1 between snapshots, 0 for status only, or the byte length of a new DDOP.
extern "C" ISOSHIM_API int isoshim_tc_tick(int request, std::uint64_t desired, int velocity, std::uint32_t distance,
    std::uint64_t *name, int *clients, int *count, int *enabled, std::uint64_t *actual, std::uint8_t *pool, int capacity) {
    if (!server || !tc->get_address_valid()) return -1;
    server->update();
    capabilities->update();
    if (tractor->get_address_valid()) {
        auto setSpeed = [&](auto &message) {
            message.set_machine_speed(static_cast<std::uint16_t>(std::min<std::int64_t>(64255, std::abs(static_cast<std::int64_t>(velocity)))));
            message.set_machine_direction_of_travel(velocity < 0 ? MachineDirection::Reverse : MachineDirection::Forward);
            message.set_machine_distance(distance);
        };
        setSpeed(speed->groundBasedSpeedTransmitData);
        setSpeed(speed->wheelBasedSpeedTransmitData);
        setSpeed(speed->machineSelectedSpeedTransmitData);
        speed->update();
    }
    const auto now = Clock::now();
    if (now < nextPoll && request < 0) return -1;
    nextPoll = now + std::chrono::milliseconds(100);
    server->request_measurement_commands();
    auto snapshot = server->get_clients();
    *clients = static_cast<int>(snapshot.size());
    *name = *actual = 0;
    *enabled = *count = 0;
    // The operator's one section strip must never drive two implements.
    if (snapshot.size() != 1) {
        if (armed) {
            std::vector<bool> off(64, false);
            server->update_section_states(off);
            server->update_section_control_enabled(false);
        }
        armed = false;
        lastName = 0;
        return 0;
    }
    auto &client = *snapshot.begin();
    auto &state = client.second;
    *name = client.first->get_NAME().get_full_name();
    *count = state.get_number_of_sections();
    if (*count > 64) { *count = 0; armed = false; return 0; }
    int length = 0;
    if (lastName != *name || lastRevision != server->revision) {
        armed = false;
        lastName = *name;
        lastRevision = server->revision;
        std::vector<std::uint8_t> bytes;
        if (state.get_pool().generate_binary_object_pool(bytes) && bytes.size() <= static_cast<size_t>(capacity)) {
            std::copy(bytes.begin(), bytes.end(), pool);
            length = static_cast<int>(bytes.size());
        }
        request = -1;
    }
    if (request == 0) {
        std::vector<bool> off(64, false);
        server->update_section_states(off);
        server->update_section_control_enabled(false);
        armed = false;
    } else if (request == 1 && *count > 0) {
        server->update_section_control_enabled(true);
        armed = true;
    } else if (!state.is_section_control_enabled()) armed = false;
    *enabled = armed && state.is_section_control_enabled();
    std::vector<bool> sections(64, false);
    for (int i = 0; i < *count; ++i) {
        if (state.get_section_actual_state(i) == SectionState::ON) *actual |= std::uint64_t(1) << i;
        sections[i] = (desired >> i) & 1;
    }
    if (*enabled) server->update_section_states(sections);
    return length;
}
