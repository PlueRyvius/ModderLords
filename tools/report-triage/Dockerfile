# ModderLords report triage: Python's standard library only, so there is nothing to install.
FROM python:3.12-slim
RUN useradd --uid 1000 --create-home triage && mkdir /data && chown triage /data
WORKDIR /app
COPY triage ./triage
USER triage
ENV PYTHONUNBUFFERED=1 DB_PATH=/data/triage.db
VOLUME /data
CMD ["python", "-m", "triage", "serve"]
