// Porazdeljena augmentacija slik: razbitje -> posiljanje -> procesiranje -> zbiranje -> prikaz.
#include <mpi.h>

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <iterator>
#include <sstream>
#include <string>
#include <vector>

namespace fs = std::filesystem;

constexpr int TAG_WORK = 1;
constexpr int TAG_RESULT = 2;

static void send_text(const std::string& text, int dest, int tag) {
    MPI_Send(text.data(), static_cast<int>(text.size()), MPI_CHAR, dest, tag, MPI_COMM_WORLD);
}

static std::string recv_text(int source, int tag) {
    MPI_Status status;
    MPI_Probe(source, tag, MPI_COMM_WORLD, &status);
    int length = 0;
    MPI_Get_count(&status, MPI_CHAR, &length);
    std::string text(length, '\0');
    MPI_Recv(text.data(), length, MPI_CHAR, source, tag, MPI_COMM_WORLD, MPI_STATUS_IGNORE);
    return text;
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

// Obdela en kos s Python skripto in vrne vrstice "slika<TAB>stevilo".
static std::string process_chunk(const std::string& chunk, int rank) {
    const std::string list_file = "/tmp/chunk_" + std::to_string(rank) + ".txt";
    const std::string result_file = "/tmp/result_" + std::to_string(rank) + ".txt";
    std::ofstream(list_file) << chunk;
    std::remove(result_file.c_str());

    const std::string command = "python3 /app/augment_chunk.py " + list_file + " " + result_file;
    if (std::system(command.c_str()) != 0) {
        std::cerr << "Rank " << rank << ": Python obdelava ni uspela\n";
        MPI_Abort(MPI_COMM_WORLD, 1);
    }

    std::ifstream in(result_file);
    return std::string(std::istreambuf_iterator<char>(in), std::istreambuf_iterator<char>());
}

int main(int argc, char** argv) {
    MPI_Init(&argc, &argv);
    int rank = 0, size = 1;
    MPI_Comm_rank(MPI_COMM_WORLD, &rank);
    MPI_Comm_size(MPI_COMM_WORLD, &size);

    const double start = MPI_Wtime();
    std::string my_chunk;

    if (rank == 0) {
        const char* env = std::getenv("INPUT_DIR");
        const auto images = list_images(env ? env : "/data/test_images");

        // 1. razbitje
        std::vector<std::string> chunks(size);
        for (size_t i = 0; i < images.size(); ++i) chunks[i % size] += images[i] + "\n";

        // 2. posiljanje
        for (int worker = 1; worker < size; ++worker) send_text(chunks[worker], worker, TAG_WORK);
        my_chunk = chunks[0];
    } else {
        my_chunk = recv_text(0, TAG_WORK);
    }

    // 3. procesiranje (tudi rank 0 obdela svoj kos)
    std::string result = process_chunk(my_chunk, rank);

    // 4. zbiranje
    if (rank != 0) {
        send_text(result, 0, TAG_RESULT);
    } else {
        for (int worker = 1; worker < size; ++worker) result += recv_text(worker, TAG_RESULT);

        // 5. prikaz
        std::istringstream lines(result);
        std::string line;
        int sources = 0, generated = 0;
        while (std::getline(lines, line)) {
            const auto tab = line.rfind('\t');
            ++sources;
            generated += std::stoi(line.substr(tab + 1));
        }
        std::cout << "Procesov: " << size << "\nIzvorne slike: " << sources
                  << "\nUstvarjene slike: " << generated
                  << "\nCas [s]: " << MPI_Wtime() - start << std::endl;
    }

    MPI_Finalize();
    return 0;
}
