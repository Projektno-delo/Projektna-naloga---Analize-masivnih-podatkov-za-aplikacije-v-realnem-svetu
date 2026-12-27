// Porazdeljena augmentacija slik: razbitje -> posiljanje -> procesiranje -> zbiranje -> prikaz.
// Slike ima samo rank 0 (master). Delavcem jih poslje po omrezju z MPI
// in po omrezju dobi nazaj ustvarjene slike.
#include <mpi.h>

#include <algorithm>
#include <cctype>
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

constexpr int TAG_COUNT = 1;
constexpr int TAG_NAME = 2;
constexpr int TAG_DATA = 3;
constexpr int TAG_INFO = 4;

struct File {
    std::string name;  // relativna pot, npr. ziga/slika.jpg
    std::string data;  // vsebina datoteke
};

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

static std::string seconds_text(double seconds) {
    std::ostringstream text;
    text << std::fixed << std::setprecision(1) << seconds << " s";
    return text.str();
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

static void send_files(const std::vector<File>& files, int dest) {
    const int count = static_cast<int>(files.size());
    MPI_Send(&count, 1, MPI_INT, dest, TAG_COUNT, MPI_COMM_WORLD);
    for (const auto& file : files) {
        send_bytes(file.name, dest, TAG_NAME);
        send_bytes(file.data, dest, TAG_DATA);
    }
}

static std::vector<File> recv_files(int source) {
    int count = 0;
    MPI_Recv(&count, 1, MPI_INT, source, TAG_COUNT, MPI_COMM_WORLD, MPI_STATUS_IGNORE);
    std::vector<File> files(count);
    for (auto& file : files) {
        file.name = recv_bytes(source, TAG_NAME);
        file.data = recv_bytes(source, TAG_DATA);
    }
    return files;
}

static std::string read_file(const fs::path& path) {
    std::ifstream in(path, std::ios::binary);
    if (!in) fail("datoteke ni mogoce prebrati: " + path.string());
    return std::string(std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>());
}

static void write_file(const fs::path& path, const std::string& data) {
    fs::create_directories(path.parent_path());
    std::ofstream out(path, std::ios::binary);
    out.write(data.data(), static_cast<std::streamsize>(data.size()));
    if (!out) fail("datoteke ni mogoce shraniti: " + path.string());
}

// Relativne poti vseh slik v vhodni mapi.
static std::vector<std::string> list_images(const fs::path& input) {
    std::vector<std::string> images;
    for (const auto& entry : fs::recursive_directory_iterator(input)) {
        std::string ext = entry.path().extension().string();
        std::transform(ext.begin(), ext.end(), ext.begin(), ::tolower);
        if (entry.is_regular_file() &&
            (ext == ".jpg" || ext == ".jpeg" || ext == ".png" || ext == ".bmp" || ext == ".webp")) {
            images.push_back(fs::relative(entry.path(), input).string());
        }
    }
    std::sort(images.begin(), images.end());
    return images;
}

// Prejete slike shrani v zacasno mapo in jih obdela z obstojeco Python kodo.
// Ustvarjene slike ostanejo na disku (vrnjena mapa/out): ce bi jih imeli v pomnilniku,
// ga pri vecjem naboru masterju zmanjka (nekaj GB).
static fs::path process_chunk(const std::vector<File>& images) {
    char pattern[] = "/tmp/augment_XXXXXX";
    if (!mkdtemp(pattern)) fail("zacasne mape ni mogoce ustvariti");
    const fs::path work = pattern, in = work / "in", out = work / "out";
    fs::create_directories(out);

    std::ofstream list(work / "list.txt");
    for (const auto& image : images) {
        write_file(in / image.name, image.data);
        list << image.name << '\n';
    }
    list.close();

    const std::string command = "INPUT_DIR=" + in.string() + " OUTPUT_DIR=" + out.string() +
                                " python3 /app/augment_chunk.py " + (work / "list.txt").string() +
                                " " + (work / "result.txt").string();
    if (std::system(command.c_str()) != 0) fail("Python obdelava ni uspela");

    fs::remove_all(in);
    return work;
}

// Relativne poti vseh datotek v mapi.
static std::vector<std::string> list_files(const fs::path& folder) {
    std::vector<std::string> names;
    for (const auto& entry : fs::recursive_directory_iterator(folder)) {
        if (entry.is_regular_file()) names.push_back(fs::relative(entry.path(), folder).string());
    }
    return names;
}

// Poslje ustvarjene slike z diska, eno po eno (enako zaporedje sporocil kot send_files).
static void send_results(const fs::path& folder, const std::vector<std::string>& names, int dest) {
    const int count = static_cast<int>(names.size());
    MPI_Send(&count, 1, MPI_INT, dest, TAG_COUNT, MPI_COMM_WORLD);
    for (const auto& name : names) {
        send_bytes(name, dest, TAG_NAME);
        send_bytes(read_file(folder / name), dest, TAG_DATA);
    }
}

// Prejme slike in vsako takoj shrani. Vrne njihovo stevilo.
static int receive_results(int source, const fs::path& output, double& received_mb) {
    int count = 0;
    MPI_Recv(&count, 1, MPI_INT, source, TAG_COUNT, MPI_COMM_WORLD, MPI_STATUS_IGNORE);
    for (int i = 0; i < count; ++i) {
        const std::string name = recv_bytes(source, TAG_NAME);
        const std::string data = recv_bytes(source, TAG_DATA);
        write_file(output / name, data);
        received_mb += data.size() / 1e6;
    }
    return count;
}

static double megabytes(const std::vector<File>& files) {
    double bytes = 0;
    for (const auto& file : files) bytes += file.data.size();
    return bytes / 1e6;
}

int main(int argc, char** argv) {
    MPI_Init(&argc, &argv);
    int rank = 0, size = 1;
    MPI_Comm_rank(MPI_COMM_WORLD, &rank);
    MPI_Comm_size(MPI_COMM_WORLD, &size);

    char host[MPI_MAX_PROCESSOR_NAME];
    int host_length = 0;
    MPI_Get_processor_name(host, &host_length);

    const char* input_env = std::getenv("INPUT_DIR");
    const char* output_env = std::getenv("OUTPUT_DIR");
    const fs::path input = input_env ? input_env : "/data/test_images";
    const fs::path output = output_env ? output_env : "/data/augmented_mpi";

    const double start = MPI_Wtime();
    std::vector<File> my_images;
    int source_count = 0;
    double sent_mb = 0, received_mb = 0;

    if (rank == 0) {
        // 1. razbitje
        const auto names = list_images(input);
        source_count = static_cast<int>(names.size());
        std::vector<std::vector<File>> chunks(size);
        for (size_t i = 0; i < names.size(); ++i) {
            chunks[i % size].push_back({names[i], read_file(input / names[i])});
        }

        // 2. posiljanje
        for (int worker = 1; worker < size; ++worker) {
            send_files(chunks[worker], worker);
            sent_mb += megabytes(chunks[worker]);
        }
        my_images = std::move(chunks[0]);
    } else {
        my_images = recv_files(0);
    }

    // 3. procesiranje (tudi rank 0 obdela svoj kos)
    const std::string me = "[" + std::string(host, host_length) + "] rank " + std::to_string(rank) + ": ";
    log_local(me + "augmentacija, zacenjam, slik: " + std::to_string(my_images.size()));
    const double work_start = MPI_Wtime();
    const fs::path work = process_chunk(my_images);
    const std::vector<std::string> results = list_files(work / "out");

    std::ostringstream info;
    info << "  rank " << rank << " (" << std::string(host, host_length) << "): "
         << my_images.size() << " slik -> " << results.size() << " ustvarjenih, "
         << std::fixed << std::setprecision(1) << MPI_Wtime() - work_start << " s";
    log_local(me + "augmentacija koncana, slik: " + std::to_string(my_images.size()) +
              " -> ustvarjenih: " + std::to_string(results.size()) + ", " + seconds_text(MPI_Wtime() - work_start));

    // 4. zbiranje
    if (rank != 0) {
        send_results(work / "out", results, 0);
        send_bytes(info.str(), 0, TAG_INFO);
        fs::remove_all(work);
    } else {
        std::vector<std::string> report = {info.str()};
        size_t generated = results.size();
        for (const auto& name : results) {
            fs::create_directories((output / name).parent_path());
            fs::copy_file(work / "out" / name, output / name, fs::copy_options::overwrite_existing);
        }
        fs::remove_all(work);
        for (int worker = 1; worker < size; ++worker) {
            generated += receive_results(worker, output, received_mb);
            report.push_back(recv_bytes(worker, TAG_INFO));
        }

        // 5. prikaz
        std::cout << "Procesov: " << size << "\n";
        for (const auto& line : report) std::cout << line << "\n";
        std::cout << std::fixed << std::setprecision(1)
                  << "Izvorne slike: " << source_count
                  << "\nUstvarjene slike: " << generated
                  << "\nMed procesi poslano / prejeto [MB]: " << sent_mb << " / " << received_mb
                  << "\nSkupni cas [s]: " << MPI_Wtime() - start << std::endl;
    }

    MPI_Finalize();
    return 0;
}
