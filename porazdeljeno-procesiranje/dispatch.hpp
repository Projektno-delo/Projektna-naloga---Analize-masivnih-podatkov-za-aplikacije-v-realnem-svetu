// Dinamicna razdelitev nalog med procese MPI (skupno za trails_mpi in sensors_mpi).
//
// Rank 0 ima vrsto nalog. Vsak delavec, ko je prost, dobi naslednjo nalogo in vrne rezultat,
// zato hitrejsi procesi naredijo vec (zajem gore traja od nekaj do nekaj deset sekund).
// Rank 0 hkrati deli naloge (glavna nit, edina klice MPI) in tudi sam racuna (druga nit).
//
// Ce delavec naloge ne more obdelati (npr. drugi racunalnik nima interneta), gre naloga nazaj
// v vrsto in jo prevzame drug proces; po dveh zaporednih napakah delavec ne dobi novih nalog.
#pragma once

#include <mpi.h>

#include <chrono>
#include <condition_variable>
#include <cstdio>
#include <cstdlib>
#include <deque>
#include <filesystem>
#include <fstream>
#include <functional>
#include <iomanip>
#include <iostream>
#include <iterator>
#include <mutex>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

#include <sys/wait.h>

namespace dispatch {

namespace fs = std::filesystem;

constexpr int TAG_RESULT = 11;  // delavec -> 0: "ready" | "ok\n<rezultat>" | "fail\n<razlog>"
constexpr int TAG_TASK = 12;    // 0 -> delavec: "<id>\n<vsebina>"; prazno sporocilo = konec
constexpr int TAG_INFO = 13;    // delavec -> 0 ob koncu: vrstica "  rank ..."
constexpr int MAX_ATTEMPTS = 3;
constexpr int MAX_FAILS_IN_ROW = 2;

inline void fail(const std::string& message) {
    std::cerr << "Napaka: " << message << std::endl;
    MPI_Abort(MPI_COMM_WORLD, 1);
}

// Izpis v dnevnik vsebnika na racunalniku, kjer proces tece (docker compose logs).
inline void log_local(const std::string& message) {
    std::ofstream log("/proc/1/fd/2", std::ios::app);
    if (log) log << message << std::endl;
}

inline double now() {
    return std::chrono::duration<double>(std::chrono::steady_clock::now().time_since_epoch()).count();
}

inline std::string fixed(double value, int decimals = 1) {
    std::ostringstream text;
    text << std::fixed << std::setprecision(decimals) << value;
    return text.str();
}

inline void send_bytes(const std::string& bytes, int dest, int tag) {
    MPI_Send(bytes.data(), static_cast<int>(bytes.size()), MPI_CHAR, dest, tag, MPI_COMM_WORLD);
}

inline std::string recv_bytes(int source, int tag) {
    MPI_Status status;
    MPI_Probe(source, tag, MPI_COMM_WORLD, &status);
    int length = 0;
    MPI_Get_count(&status, MPI_CHAR, &length);
    std::string bytes(length, '\0');
    MPI_Recv(bytes.data(), length, MPI_CHAR, source, tag, MPI_COMM_WORLD, MPI_STATUS_IGNORE);
    return bytes;
}

// Kot recv_bytes, a med cakanjem ne zaseda procesorja (Open MPI pri blokirajocem MPI_Recv
// ves cas preverja omrezje, kar bi upocasnilo druge procese na istem racunalniku).
inline std::string recv_bytes_idle(int source, int tag) {
    int flag = 0;
    while (true) {
        MPI_Iprobe(source, tag, MPI_COMM_WORLD, &flag, MPI_STATUS_IGNORE);
        if (flag) return recv_bytes(source, tag);
        std::this_thread::sleep_for(std::chrono::milliseconds(2));
    }
}

inline std::string read_file(const fs::path& path) {
    std::ifstream in(path, std::ios::binary);
    if (!in) fail("datoteke ni mogoce prebrati: " + path.string());
    return std::string(std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>());
}

inline void write_file(const fs::path& path, const std::string& data) {
    std::ofstream out(path, std::ios::binary);
    out.write(data.data(), static_cast<std::streamsize>(data.size()));
    if (!out) fail("datoteke ni mogoce shraniti: " + path.string());
}

// Argument za lupino v enojnih narekovajih.
inline std::string quote(const std::string& text) {
    std::string quoted = "'";
    for (char c : text) quoted += c == '\'' ? std::string("'\\''") : std::string(1, c);
    return quoted + "'";
}

// Pozene ukaz v lupini in vrne njegovo izhodno kodo.
inline int run_command(const std::string& command) {
    std::cout.flush();
    const int status = std::system(command.c_str());
    return WIFEXITED(status) ? WEXITSTATUS(status) : 1;
}

inline std::string json_string(const std::string& text) {
    std::ostringstream out;
    out << '"';
    for (unsigned char c : text) {
        if (c == '"' || c == '\\') out << '\\' << c;
        else if (c < 0x20) out << "\\u" << std::hex << std::setw(4) << std::setfill('0') << int(c) << std::dec;
        else out << c;
    }
    out << '"';
    return out.str();
}

struct Task {
    int id = 0;
    std::string payload;  // pri trails_mpi opis gore, pri sensors_mpi pot do paketa
    int attempts = 0;
};

// Vrsta nalog na ranku 0. Uporabljata jo nit za deljenje in nit, ki racuna na ranku 0.
class Queue {
public:
    void push(Task task) {
        std::lock_guard<std::mutex> lock(mutex_);
        tasks_.push_back(std::move(task));
        changed_.notify_all();
    }

    // Novih nalog ne bo vec (do takrat procesi cakajo, ce je vrsta prazna).
    void close() {
        std::lock_guard<std::mutex> lock(mutex_);
        closed_ = true;
        changed_.notify_all();
    }

    bool try_take(Task& task) {
        std::lock_guard<std::mutex> lock(mutex_);
        if (tasks_.empty()) return false;
        task = std::move(tasks_.front());
        tasks_.pop_front();
        ++outstanding_;
        return true;
    }

    // Caka na nalogo; vrne false, ko je vsega konec.
    bool take(Task& task) {
        std::unique_lock<std::mutex> lock(mutex_);
        changed_.wait(lock, [&] { return !tasks_.empty() || (closed_ && outstanding_ == 0); });
        if (tasks_.empty()) return false;
        task = std::move(tasks_.front());
        tasks_.pop_front();
        ++outstanding_;
        return true;
    }

    void done() {
        std::lock_guard<std::mutex> lock(mutex_);
        --outstanding_;
        changed_.notify_all();
    }

    // Neuspela naloga gre nazaj v vrsto (najvec MAX_ATTEMPTS poskusov). Vrne false, ce je opuscena.
    bool retry(Task task) {
        std::lock_guard<std::mutex> lock(mutex_);
        --outstanding_;
        const bool again = ++task.attempts < MAX_ATTEMPTS;
        if (again) tasks_.push_back(std::move(task));
        else ++dropped_;
        changed_.notify_all();
        return again;
    }

    bool finished() {
        std::lock_guard<std::mutex> lock(mutex_);
        return closed_ && tasks_.empty() && outstanding_ == 0;
    }

    int dropped() {
        std::lock_guard<std::mutex> lock(mutex_);
        return dropped_;
    }

private:
    std::mutex mutex_;
    std::condition_variable changed_;
    std::deque<Task> tasks_;
    bool closed_ = false;
    int outstanding_ = 0;
    int dropped_ = 0;
};

struct Result {
    bool ok = false;
    std::string body;  // rezultat ali razlog napake
    long units = 0;    // npr. stevilo poti ali meritev
};

struct Options {
    // Obdelava ene naloge (na vseh rankih). Klice se lahko iz dveh niti hkrati na ranku 0.
    std::function<Result(const std::string& payload)> process;
    // Rank 0: vsebina, ki se poslje za nalogo (privzeto task.payload).
    std::function<std::string(const Task&)> payload_for;
    // Rank 0: shrani rezultat naloge (klici so zaporedni).
    std::function<void(const Task&, std::string&& body, int rank)> collect;
    // Opis dela za vrstico "rank": npr. "12 gora -> 85 poti".
    std::function<std::string(int tasks, long units)> describe;
    std::string label;  // za dnevnik vsebnika, npr. "zajem poti"
};

struct Summary {
    std::vector<std::string> rank_lines;  // rank 0 prvi
    double sent_mb = 0;                   // vsebina nalog, poslana drugim procesom
    double received_mb = 0;               // rezultati, prejeti od drugih procesov
    int dropped = 0;
};

inline std::string host_name() {
    char host[MPI_MAX_PROCESSOR_NAME];
    int length = 0;
    MPI_Get_processor_name(host, &length);
    return std::string(host, length);
}

inline std::string rank_line(int rank, const std::string& host, const std::string& work, double seconds) {
    return "  rank " + std::to_string(rank) + " (" + host + "): " + work + ", " + fixed(seconds) + " s";
}

// Pozenejo ga vsi ranki. Rank 0 mora pred klicem napolniti vrsto (ali jo polniti iz druge niti
// in jo na koncu zapreti). Vrne povzetek na ranku 0.
inline Summary run(Queue& queue, const Options& options) {
    int rank = 0, size = 1;
    MPI_Comm_rank(MPI_COMM_WORLD, &rank);
    MPI_Comm_size(MPI_COMM_WORLD, &size);
    const std::string host = host_name();
    const std::string me = "[" + host + "] rank " + std::to_string(rank) + ": ";
    auto payload_for = options.payload_for ? options.payload_for : [](const Task& task) { return task.payload; };
    Summary summary;

    if (rank != 0) {
        log_local(me + options.label + ", zacenjam");
        int tasks = 0;
        long units = 0;
        double busy = 0;
        send_bytes("ready", 0, TAG_RESULT);
        while (true) {
            const std::string message = recv_bytes_idle(0, TAG_TASK);
            if (message.empty()) break;
            const std::string payload = message.substr(message.find('\n') + 1);
            const double start = now();
            Result result = options.process(payload);
            busy += now() - start;
            if (result.ok) {
                ++tasks;
                units += result.units;
            } else {
                log_local(me + "naloge ni mogoce obdelati: " + result.body);
            }
            send_bytes((result.ok ? "ok\n" : "fail\n") + result.body, 0, TAG_RESULT);
        }
        const std::string work = options.describe(tasks, units);
        log_local(me + options.label + " koncan: " + work + ", " + fixed(busy) + " s");
        send_bytes(rank_line(rank, host, work, busy), 0, TAG_INFO);
        return summary;
    }

    std::mutex collect_mutex;

    // Rank 0 racuna v svoji niti, glavna nit pa deli naloge.
    int local_tasks = 0;
    long local_units = 0;
    double local_busy = 0;
    std::thread local([&] {
        Task task;
        while (queue.take(task)) {
            const double start = now();
            Result result = options.process(payload_for(task));
            local_busy += now() - start;
            if (result.ok) {
                ++local_tasks;
                local_units += result.units;
                {
                    std::lock_guard<std::mutex> lock(collect_mutex);
                    options.collect(task, std::move(result.body), 0);
                }
                queue.done();
            } else {
                queue.retry(task);
            }
        }
    });

    std::vector<Task> current(size);
    std::vector<bool> idle(size, false);
    std::vector<int> fails(size, 0);
    int active = size - 1;
    while (active > 0) {
        bool progress = false;
        int flag = 0;
        MPI_Status status;
        MPI_Iprobe(MPI_ANY_SOURCE, TAG_RESULT, MPI_COMM_WORLD, &flag, &status);
        if (flag) {
            const int source = status.MPI_SOURCE;
            std::string message = recv_bytes(source, TAG_RESULT);
            const size_t split = message.find('\n');
            const std::string kind = message.substr(0, split);
            std::string body = split == std::string::npos ? "" : message.substr(split + 1);
            if (kind == "ok") {
                summary.received_mb += body.size() / 1e6;
                fails[source] = 0;
                {
                    std::lock_guard<std::mutex> lock(collect_mutex);
                    options.collect(current[source], std::move(body), source);
                }
                queue.done();
            } else if (kind == "fail") {
                ++fails[source];
                const bool again = queue.retry(current[source]);
                std::cout << "[GRUCA] rank " << source << " naloge ni obdelal (" << body << "), "
                          << (again ? "prevzame jo drug proces." : "naloga je opuscena.") << std::endl;
            }
            idle[source] = true;
            progress = true;
        }

        for (int worker = 1; worker < size; ++worker) {
            if (!idle[worker]) continue;
            Task task;
            if (fails[worker] >= MAX_FAILS_IN_ROW) {
                std::cout << "[GRUCA] rank " << worker << " ne dobi vec nalog (" << MAX_FAILS_IN_ROW
                          << " zaporedni napaki)." << std::endl;
            } else if (queue.try_take(task)) {
                const std::string payload = payload_for(task);
                summary.sent_mb += payload.size() / 1e6;
                send_bytes(std::to_string(task.id) + "\n" + payload, worker, TAG_TASK);
                current[worker] = std::move(task);
                idle[worker] = false;
                progress = true;
                continue;
            } else if (!queue.finished()) {
                continue;  // naloge se lahko se pojavijo (polnjenje vrste ali ponovni poskus)
            }
            send_bytes("", worker, TAG_TASK);
            idle[worker] = false;
            --active;
            progress = true;
        }

        if (!progress) std::this_thread::sleep_for(std::chrono::milliseconds(2));
    }
    local.join();

    summary.rank_lines.push_back(rank_line(0, host, options.describe(local_tasks, local_units), local_busy));
    for (int worker = 1; worker < size; ++worker) summary.rank_lines.push_back(recv_bytes(worker, TAG_INFO));
    summary.dropped = queue.dropped();
    return summary;
}

}  // namespace dispatch
