# Node.js in knjiznice backenda za porazdeljeni zajem poti (trails_mpi klice trail-scraper.js).
FROM node:20-bookworm-slim AS scraper
WORKDIR /hribovc
COPY razvoj-aplikacij-za-internet/backend/package*.json ./
RUN npm ci --omit=dev

FROM python:3.11-slim

RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        g++ openmpi-bin libopenmpi-dev openssh-client openssh-server iproute2 libgl1 libglib2.0-0 \
    && rm -rf /var/lib/apt/lists/*

COPY osnove-racunalniskega-vida/requirements.txt /tmp/requirements.txt
RUN pip install --no-cache-dir -r /tmp/requirements.txt pymongo==4.10.1

COPY --from=scraper /usr/local/bin/node /usr/local/bin/node
COPY --from=scraper /hribovc/node_modules /hribovc/node_modules
COPY razvoj-aplikacij-za-internet/backend/trail-scraper.js razvoj-aplikacij-za-internet/backend/db.js /hribovc/
COPY razvoj-aplikacij-za-internet/backend/services/trailService.js /hribovc/services/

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
     porazdeljeno-procesiranje/compare.py porazdeljeno-procesiranje/stop_workers.py \
     porazdeljeno-procesiranje/dispatch.hpp porazdeljeno-procesiranje/trails_mpi.cpp \
     porazdeljeno-procesiranje/sensors_mpi.cpp porazdeljeno-procesiranje/sensor_tasks.py /app/
RUN mpicxx -std=c++17 -O2 -Wall -o /app/augment_mpi /app/augment_mpi.cpp \
    && mpicxx -std=c++17 -O2 -Wall -fopenmp -o /app/grid_mpi /app/grid_mpi.cpp \
    && mpicxx -std=c++17 -O2 -Wall -pthread -o /app/trails_mpi /app/trails_mpi.cpp \
    && mpicxx -std=c++17 -O2 -Wall -fopenmp -pthread -o /app/sensors_mpi /app/sensors_mpi.cpp

# mpirun privzeto noce teci kot root
ENV OMPI_ALLOW_RUN_AS_ROOT=1
ENV OMPI_ALLOW_RUN_AS_ROOT_CONFIRM=1
WORKDIR /app
