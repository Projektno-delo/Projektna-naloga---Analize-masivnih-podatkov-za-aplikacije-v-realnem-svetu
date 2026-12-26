FROM python:3.11-slim

RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        g++ openmpi-bin libopenmpi-dev libgl1 libglib2.0-0 \
    && rm -rf /var/lib/apt/lists/*

COPY osnove-racunalniskega-vida/requirements.txt /tmp/requirements.txt
RUN pip install --no-cache-dir -r /tmp/requirements.txt

WORKDIR /app
COPY porazdeljeno-procesiranje/augment_mpi.cpp porazdeljeno-procesiranje/augment_chunk.py ./
RUN mpicxx -std=c++17 -O2 -Wall -o augment_mpi augment_mpi.cpp

# mpirun privzeto noce teci kot root
ENV OMPI_ALLOW_RUN_AS_ROOT=1
ENV OMPI_ALLOW_RUN_AS_ROOT_CONFIRM=1
