import { useEffect, useRef, useState } from 'react'
import { useProcessingJob } from '../utils/useProcessingJob'
import ProcessingOutput from './ProcessingOutput'
import './Processing.css'

const POSES = [
  'Poglej naravnost v kamero',
  'Poglej naravnost v kamero',
  'Rahlo obrni glavo v levo',
  'Še malo v levo',
  'Rahlo obrni glavo v desno',
  'Še malo v desno',
  'Rahlo dvigni brado',
  'Rahlo spusti brado',
  'Rahlo nagni glavo',
  'Spet naravnost in se nasmehni',
]
const SECONDS_BETWEEN_PHOTOS = 2

const wait = (ms) => new Promise(resolve => setTimeout(resolve, ms))

function FaceSetup({ email, password }) {
  const videoRef = useRef(null)
  const streamRef = useRef(null)
  const mounted = useRef(true)
  const [capturing, setCapturing] = useState(false)
  const [taken, setTaken] = useState(0)
  const [cameraError, setCameraError] = useState('')
  const { job, running, start } = useProcessingJob()

  const stopCamera = () => {
    streamRef.current?.getTracks().forEach(track => track.stop())
    streamRef.current = null
  }

  useEffect(() => {
    mounted.current = true
    return () => {
      mounted.current = false
      stopCamera()
    }
  }, [])

  const takePhoto = () => {
    const video = videoRef.current
    const canvas = document.createElement('canvas')
    canvas.width = video.videoWidth
    canvas.height = video.videoHeight
    canvas.getContext('2d').drawImage(video, 0, 0)
    return canvas.toDataURL('image/jpeg', 0.9)
  }

  const setUp = async () => {
    setCameraError('')
    setTaken(0)

    try {
      if (!navigator.mediaDevices?.getUserMedia) {
        throw new Error('Brskalnik dovoli kamero samo na localhost ali prek HTTPS.')
      }
      streamRef.current = await navigator.mediaDevices.getUserMedia({ video: { facingMode: 'user' } })
      setCapturing(true)
      videoRef.current.srcObject = streamRef.current
      await videoRef.current.play()

      const images = []
      while (images.length < POSES.length) {
        await wait(SECONDS_BETWEEN_PHOTOS * 1000)
        if (!mounted.current) return
        images.push(takePhoto())
        setTaken(images.length)
      }

      stopCamera()
      setCapturing(false)
      await start('/face-enroll', { email, password, images })
    } catch (error) {
      stopCamera()
      setCapturing(false)
      setCameraError(`Kamera ni na voljo: ${error.message}`)
    }
  }

  const done = Boolean(job?.profile_saved)

  return (
    <div className="processing-block">
      <video ref={videoRef} className="face-video" muted playsInline hidden={!capturing} />
      {capturing && (
        <>
          <p className="face-hint">{POSES[Math.min(taken, POSES.length - 1)]}</p>
          <p className="processing-step">Fotografija {Math.min(taken + 1, POSES.length)} od {POSES.length}</p>
        </>
      )}
      {cameraError && <p className="processing-error">{cameraError}</p>}
      {done && <p className="face-hint">2FA je vzpostavljen.</p>}
      {!capturing && !running && !done && (
        <button type="button" className="auth-btn" onClick={setUp}>Vzpostavi 2FA</button>
      )}
      <ProcessingOutput job={job} />
    </div>
  )
}

export default FaceSetup
