// Porazdeljeno iskanje hiperparametrov SVM: razbitje -> posiljanje -> procesiranje -> zbiranje -> prikaz.
// MPI razdeli naloge med vozlisca, OpenMP pa znotraj vozlisca pozene vec Python procesov hkrati.
// Ucne podatke ima samo rank 0 (master), delavci jih dobijo po omrezju.
#include <mpi.h>
#include <omp.h>

#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <iostream>
#include <iterator>
#include <sstream>
#include <string>
#include <vector>

namespace fs = std::filesystem;

constexpr int TAG_SCORES = 1;
constexpr int TAG_INFO = 2;

static void fail(const std::string& message) {
    std::cerr << "Napaka: " << message << std::endl;
    MPI_Abort(MPI_COMM_WORLD, 1);
}

// Izpis v dnevnik vsebnika na racunalniku, kjer proces tece (docker compose logs),
// da se tudi na drugem racunalniku vidi, kaj dela.
static void log_local(const std::string& message) {
    std::ofstream log("/proc/1/fd/2", std::ios::app);
    if (log) log << message << std::endl;
}

static void send_bytes(const std::string& bytes, int dest, int tag) {
    MPI_Send(bytes.data(), static_cast<int>(bytes.size()), MPI_CHAR, dest, tag, MPI_COMM_WORLD);
}

static std::string recv_bytes(int source, int tag) {
    MPI_Status status;
    MPI_Probe(source, tag, MPI_COMM_WORLD, &status);
    int length = 0;
    MPI_Get_count(&status, MPI_CHAR, &length);
    std::string bytes(length, '\0');
    MPI_Recv(bytes.data(), length, MPI_CHAR, source, tag, MPI_COMM_WORLD, MPI_STATUS_IGNORE);
    return bytes;
}

static std::string read_file(const fs::path& path) {
    std::ifstream in(path, std::ios::binary);
    if (!in) fail("datoteke ni mogoce prebrati: " + path.string());
    return std::string(std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>());
}

static void write_file(const fs::path& path, const std::string& data) {
    std::ofstream out(path, std::ios::binary);
    out.write(data.data(), static_cast<std::streamsize>(data.size()));
    if (!out) fail("datoteke ni mogoce shraniti: " + path.string());
}

static int run_python(const std::string& arguments) {
    std::cout.flush();
    // En Python proces = ena nit, sicer si procesi med seboj jemljejo jedra.
    return std::system(("OMP_NUM_THREADS=1 python3 /app/grid_tasks.py " + arguments).c_str());
}

int main(int argc, char** argv) {
    int provided = 0;
    MPI_Init_thread(&argc, &argv, MPI_THREAD_FUNNELED, &provided);
    int rank = 0, size = 1;
    MPI_Comm_rank(MPI_COMM_WORLD, &rank);
    MPI_Comm_size(MPI_COMM_WORLD, &size);

    char host[MPI_MAX_PROCESSOR_NAME];
    int host_length = 0;
    MPI_Get_processor_name(host, &host_length);

    // Privzeto ena nit na proces; vec z: mpirun -x OMP_NUM_THREADS=2 ...
    const int threads = std::getenv("OMP_NUM_THREADS") ? omp_get_max_threads() : 1;

    char pattern[] = "/tmp/grid_XXXXXX";
    if (!mkdtemp(pattern)) fail("zacasne mape ni mogoce ustvariti");
    const fs::path work = pattern;
    const fs::path train = work / "train.npz";

    const double start = MPI_Wtime();

    // 1. razbitje: nalaganje, delitev in normalizacija podatkov
    std::string data;
    if (rank == 0) {
        if (run_python("prepare " + work.string()) != 0) fail("priprava podatkov ni uspela");
        data = read_file(train);
    }

    // 2. posiljanje: vsi dobijo iste ucne podatke
    const double search_start = MPI_Wtime();
    int length = static_cast<int>(data.size());
    MPI_Bcast(&length, 1, MPI_INT, 0, MPI_COMM_WORLD);
    data.resize(length);
    MPI_Bcast(data.data(), length, MPI_CHAR, 0, MPI_COMM_WORLD);
    if (rank != 0) write_file(train, data);

    // 3. procesiranje: proces 'rank', nit 't' dobi vsako (size * threads)-to nalogo
    const std::string me = "[" + std::string(host, host_length) + "] rank " + std::to_string(rank) + ": ";
    log_local(me + "iskanje SVM, zacenjam");
    const double work_start = MPI_Wtime();
    std::vector<int> status(threads, 0);
    #pragma omp parallel for num_threads(threads) schedule(static, 1)
    for (int t = 0; t < threads; ++t) {
        status[t] = run_python("fit " + train.string() + " " + std::to_string(rank + size * t) + " " +
                               std::to_string(size * threads) + " " +
                               (work / ("scores" + std::to_string(t))).string());
    }
    std::string scores;
    for (int t = 0; t < threads; ++t) {
        if (status[t] != 0) fail("ucenje v Pythonu ni uspelo");
        scores += read_file(work / ("scores" + std::to_string(t)));
    }

    int tasks = 0;
    for (char c : scores) tasks += c == '\n';
    std::ostringstream info;
    info << "  rank " << rank << " (" << std::string(host, host_length) << "): " << tasks
         << " nalog, niti: " << threads << ", " << std::fixed << std::setprecision(1)
         << MPI_Wtime() - work_start << " s";
    std::ostringstream done;
    done << me << "iskanje SVM koncano, nalog: " << tasks << ", " << std::fixed << std::setprecision(1)
         << MPI_Wtime() - work_start << " s";
    log_local(done.str());

    // 4. zbiranje
    if (rank != 0) {
        send_bytes(scores, 0, TAG_SCORES);
        send_bytes(info.str(), 0, TAG_INFO);
    } else {
        std::vector<std::string> report = {info.str()};
        for (int worker = 1; worker < size; ++worker) {
            scores += recv_bytes(worker, TAG_SCORES);
            report.push_back(recv_bytes(worker, TAG_INFO));
        }
        const double search_seconds = MPI_Wtime() - search_start;
        write_file(work / "scores.txt", scores);

        // 5. prikaz: izbira najboljsih parametrov, koncni model in porocilo
        if (run_python("finish " + work.string() + " " + (work / "scores.txt").string() + " " +
                       std::to_string(size) + " " + std::to_string(threads) + " " +
                       std::to_string(search_seconds)) != 0) {
            fail("izdelava koncnega modela ni uspela");
        }
        std::cout << "Procesov: " << size << "\n";
        for (const auto& line : report) std::cout << line << "\n";
        std::cout << std::fixed << std::setprecision(1)
                  << "Cas iskanja [s]: " << search_seconds
                  << "\nSkupni cas [s]: " << MPI_Wtime() - start << std::endl;
    }

    fs::remove_all(work);
    MPI_Finalize();
    return 0;
}
