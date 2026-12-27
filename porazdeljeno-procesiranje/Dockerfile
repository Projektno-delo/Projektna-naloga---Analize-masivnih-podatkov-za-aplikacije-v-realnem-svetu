FROM python:3.11-slim

RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        g++ openmpi-bin libopenmpi-dev openssh-client openssh-server iproute2 libgl1 libglib2.0-0 \
    && rm -rf /var/lib/apt/lists/*

COPY osnove-racunalniskega-vida/requirements.txt /tmp/requirements.txt
RUN pip install --no-cache-dir -r /tmp/requirements.txt

# SSH brez gesla med vozlisci. Vsa vozlisca uporabljajo isto sliko, torej isti kljuc.
# Samo za lokalni razvoj: te slike ne objavljaj.
RUN mkdir -p /run/sshd /root/.ssh \
    && ssh-keygen -q -t ed25519 -N "" -f /root/.ssh/id_ed25519 \
    && cp /root/.ssh/id_ed25519.pub /root/.ssh/authorized_keys \
    && printf 'Host *\n  StrictHostKeyChecking no\n  UserKnownHostsFile /dev/null\n  LogLevel ERROR\n' >> /etc/ssh/ssh_config \
    && printf 'PermitTunnel point-to-point\nClientAliveInterval 5\nClientAliveCountMax 3\n' >> /etc/ssh/sshd_config

COPY osnove-racunalniskega-vida/augment_images.py osnove-racunalniskega-vida/train_model.py \
     osnove-racunalniskega-vida/face_name_preview.py /orv/
COPY porazdeljeno-procesiranje/augment_mpi.cpp porazdeljeno-procesiranje/augment_chunk.py \
     porazdeljeno-procesiranje/grid_mpi.cpp porazdeljeno-procesiranje/grid_tasks.py \
     porazdeljeno-procesiranje/build_profile.py porazdeljeno-procesiranje/cluster_service.py \
     porazdeljeno-procesiranje/compare.py porazdeljeno-procesiranje/stop_workers.py /app/
RUN mpicxx -std=c++17 -O2 -Wall -o /app/augment_mpi /app/augment_mpi.cpp \
    && mpicxx -std=c++17 -O2 -Wall -fopenmp -o /app/grid_mpi /app/grid_mpi.cpp

# mpirun privzeto noce teci kot root
ENV OMPI_ALLOW_RUN_AS_ROOT=1
ENV OMPI_ALLOW_RUN_AS_ROOT_CONFIRM=1
WORKDIR /app
