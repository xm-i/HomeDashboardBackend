properties([
  disableConcurrentBuilds(),
  pipelineTriggers([githubPush()])
])

node {
  try{
    stage('CheckOut'){
      checkout([$class: 'GitSCM', branches: [[name: '*/master']], doGenerateSubmoduleConfigurations: false, extensions: [[$class: 'SubmoduleOption', disableSubmodules: false, parentCredentials: false, recursiveSubmodules: true, reference: '', trackingSubmodules: false]], submoduleCfg: [], userRemoteConfigs: [[url: 'https://github.com/xm-i/HomeDashboardBackend']]])
    }

    stage('Configuration'){
      configFileProvider([configFile(fileId: '626675d6-7479-4537-88d9-5dc14eb34765', targetLocation: 'Back/appsettings.json')]) {}
    }

    stage('Build'){
      dotnetBuild configuration: 'Release', project: 'HomeDashboard.sln', sdk: '.NET10', unstableIfWarnings: true
    }

    withCredentials( \
        bindings: [sshUserPrivateKey( \
          credentialsId: '02c7532f-3df9-4393-bddb-eca365b6fef9', \
          keyFileVariable: 'SSH_KEY')]) {

      stage('Deploy'){
        sh 'scp -pr -i ${SSH_KEY} ./Back/bin/Release/net10.0/* root@dashboard-ap.internal:/opt/back-end-api-service'
      }

      stage('Restart'){
        sh 'ssh -i ${SSH_KEY} root@dashboard-ap.internal service back_end_api restart'
      }
    }

    stage('Notify Slack'){
      slackSend(
        color: 'good',
        message: "ダッシュボード(BackEndApi)のデプロイが完了しました。"
      )
    }
  }catch( Exception e ) {
      slackSend(
        color: 'danger',
        message: "ダッシュボード(BackEndApi)のデプロイに失敗しました。"
      )
      throw e
  }
}